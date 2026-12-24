#!/usr/bin/env pwsh
<#
.SYNOPSIS
CPU-samples one solution open with dotnet-trace and summarizes where the UI thread spends its time.

.DESCRIPTION
Prints the top frames by inclusive and exclusive time on the thread that did the open, and writes the raw
speedscope file for https://speedscope.app.

.PARAMETER Thread
A frame that only the wanted thread runs. Thread-time sampling gives every thread the full wall time, so the thread
is picked by this: SharpDevelopMain.Main is the UI thread, SolutionLoader.ReadSolution the solution builder.

.EXAMPLE
tests/bench/profile-open.ps1 ~/src/aspire/Aspire.slnx -Seconds 45 -Out trace

.EXAMPLE
tests/bench/profile-open.ps1 -SummarizeOnly trace.speedscope.json
#>
[CmdletBinding(DefaultParameterSetName = 'Open')]
param(
    [Parameter(Mandatory, Position = 0, ParameterSetName = 'Open')][string]$Solution,
    [Parameter(ParameterSetName = 'Open')][int]$Seconds = 45,
    [Parameter(ParameterSetName = 'Open')][string]$Out = (Join-Path ([IO.Path]::GetTempPath()) 'od-open'),
    [Parameter(Mandatory, ParameterSetName = 'Summarize')][string]$SummarizeOnly,
    [int]$Top = 45,
    [string]$Thread = 'SharpDevelopMain.Main'
)
. "$PSScriptRoot/bench-common.ps1"

# A trace has millions of events: too many for a PowerShell loop.
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

public static class Speedscope
{
    public static void Summarize(string path, int top, string marker)
    {
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        var frames = document.RootElement.GetProperty("shared").GetProperty("frames").EnumerateArray().Select(f => f.GetProperty("name").GetString()).ToArray();
        var marked = Enumerable.Range(0, frames.Length).Where(i => frames[i].Contains(marker)).ToHashSet();
        var profiles = document.RootElement.GetProperty("profiles").EnumerateArray().ToArray();
        var main = profiles.MaxBy(p => marked.Count > 0 ? MarkedWeight(p, marked) : Weight(p));
        double total = Weight(main);
        var inclusive = new Dictionary<string, double>();
        var exclusive = new Dictionary<string, double>();
        if (IsSampled(main))
        {
            foreach (var (sample, weight) in Samples(main))
            {
                foreach (int frame in sample.Distinct())
                    Add(inclusive, frames[frame], weight);
                if (sample.Length > 0)
                    Add(exclusive, frames[sample[^1]], weight);
            }
        }
        else
        {
            var stack = new List<(int Frame, double At)>();
            foreach (var e in main.GetProperty("events").EnumerateArray())
            {
                double at = e.GetProperty("at").GetDouble();
                if (e.GetProperty("type").GetString() == "O")
                {
                    stack.Add((e.GetProperty("frame").GetInt32(), at));
                    continue;
                }
                var (frame, start) = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                if (stack.TrueForAll(s => s.Frame != frame))
                    Add(inclusive, frames[frame], at - start);
                Add(exclusive, frames[frame], at - start);
                if (stack.Count > 0)
                    Add(exclusive, frames[stack[^1].Frame], start - at);
            }
        }
        string unit = main.TryGetProperty("unit", out var u) ? u.GetString() : "";
        Console.WriteLine($"thread: {main.GetProperty("name").GetString()}  total: {total:F0} {unit}");
        Show("inclusive", inclusive, total, top);
        Show("exclusive", exclusive, total, top);
    }

    static bool IsSampled(JsonElement profile) => profile.GetProperty("type").GetString() == "sampled";

    static IEnumerable<(int[] Sample, double Weight)> Samples(JsonElement profile) =>
        profile.GetProperty("samples").EnumerateArray().Zip(profile.GetProperty("weights").EnumerateArray(),
            (sample, weight) => (sample.EnumerateArray().Select(f => f.GetInt32()).ToArray(), weight.GetDouble()));

    static double Weight(JsonElement profile) => IsSampled(profile)
        ? profile.GetProperty("weights").EnumerateArray().Sum(w => w.GetDouble())
        : profile.GetProperty("endValue").GetDouble() - profile.GetProperty("startValue").GetDouble();

    static double MarkedWeight(JsonElement profile, HashSet<int> marked) => IsSampled(profile)
        ? Samples(profile).Where(s => s.Sample.Any(marked.Contains)).Sum(s => s.Weight)
        : profile.GetProperty("events").EnumerateArray().Any(e => marked.Contains(e.GetProperty("frame").GetInt32())) ? 1 : 0;

    static void Add(Dictionary<string, double> sums, string name, double value) =>
        sums[name] = sums.GetValueOrDefault(name) + value;

    static void Show(string title, Dictionary<string, double> sums, double total, int top)
    {
        Console.WriteLine($"\n== {title}");
        foreach (var (name, value) in sums.OrderByDescending(s => s.Value).Take(top))
            Console.WriteLine($"{100 * value / total,5:F1}%  {(name.Length > 160 ? name[..160] : name)}");
    }
}
'@

if ($SummarizeOnly) {
    [Speedscope]::Summarize((Resolve-Path $SummarizeOnly).ProviderPath, $Top, $Thread)
    return
}
$Solution = (Resolve-Path $Solution).ProviderPath
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
$configuration = New-TemporaryFolder 'od-prof-'
$app = Start-App $configuration "$Out.app.log"
try {
    Wait-Ready $app | Out-Null
    Start-Sleep -Seconds 5
    $process = (Invoke-Action 'od.process.cpu').processId
    $root = Get-DotnetRoot
    $tools = Join-Path $HOME '.dotnet/tools'
    $duration = [TimeSpan]::FromSeconds($Seconds).ToString('hh\:mm\:ss')
    $trace = Start-Process (Join-Path $tools ($IsWindows ? 'dotnet-trace.exe' : 'dotnet-trace')) -PassThru -Environment @{ DOTNET_ROOT = $root } `
        -ArgumentList 'collect', '-p', $process, '--profile', 'dotnet-sampled-thread-time', '--format', 'Speedscope', '--duration', $duration, '-o', "`"$Out.nettrace`"" `
        -RedirectStandardOutput "$Out.trace.log" -RedirectStandardError "$Out.trace.err"
    Start-Sleep -Seconds 3
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Invoke-Action 'od.open-solution' $Solution | Out-Null
    [Console]::Error.WriteLine(('open call {0:F1}s (under tracing)' -f $clock.Elapsed.TotalSeconds))
    if (-not $trace.WaitForExit(1000 * ($Seconds + 120))) { throw 'dotnet-trace did not finish' }
}
finally {
    Stop-App $app
    Remove-Item $configuration -Recurse -Force -ErrorAction SilentlyContinue
}
[Console]::Error.WriteLine("speedscope: $Out.speedscope.json")
[Speedscope]::Summarize("$Out.speedscope.json", $Top, $Thread)
