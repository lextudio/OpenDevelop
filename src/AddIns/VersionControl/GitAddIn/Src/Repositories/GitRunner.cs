#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.GitAddIn.Repositories;

public sealed record GitResult(int ExitCode, string Output, string Error)
{
    public bool Success => ExitCode == 0;

    /// <summary>What git said went wrong. Merge conflicts, for one, are told on standard output.</summary>
    public string Problem => string.Join("\n", new[] { Error.Trim(), Output.Trim() }.Where(text => text.Length > 0)) is { Length: > 0 } text
        ? text : "git ended with exit code " + ExitCode + ".";
}

public sealed class GitException(string message) : Exception(message);

/// <summary>Runs the user's git and returns what it says.</summary>
public sealed class GitRunner
{
    /// <summary>
    /// For every command. A cloned repository's own configuration can name programs that git runs even for a command that only
    /// reads (core.fsmonitor, log.showSignature with gpg.program), so these are off, as everywhere in the IDE.
    /// </summary>
    static readonly string[] CommonArguments = ["--no-pager", "-c", "core.fsmonitor=false", "-c", "log.showSignature=false", "-c", "color.ui=false", "-c", "core.quotePath=false"];

    readonly Func<string?> findGit;
    readonly IProgramProcessStarter? starter;

    /// <param name="findGit">The path of git, or null when there is none; by default the first one found.</param>
    /// <param name="starter">Starts git instead of the IDE's starter.</param>
    public GitRunner(Func<string?>? findGit = null, IProgramProcessStarter? starter = null)
    {
        this.findGit = findGit ?? (() => GitExecutable.Find(null));
        this.starter = starter;
    }

    /// <param name="readOnly">The command only looks: it must not take the index lock, which would fail the user's own git.</param>
    /// <param name="mayAsk">The user started it, so a credential helper may open its window.</param>
    public async Task<GitResult> RunAsync(string directory, IEnumerable<string> arguments, bool readOnly = true, string? input = null, bool mayAsk = true, CancellationToken cancellationToken = default)
    {
        string git = findGit() ?? throw new GitException(Texts.L("GitNotFound"));
        cancellationToken.ThrowIfCancellationRequested();
        IProgramProcess process;
        try {
            process = (starter ?? ChildProcessStarter.Current).Start(new ProgramProcessStart {
                Executable = git,
                Arguments = [.. CommonArguments, .. arguments],
                WorkingDirectory = directory,
                Environment = GetEnvironment(readOnly, mayAsk),
                RedirectInput = true,
                Output = ProgramOutput.Separate,
            });
        } catch (Win32Exception ex) {
            throw new GitException(Texts.L("GitDidNotStart", ex.Message));
        }
        using (process) {
            // Both at once: git blocks when the pipe that nobody reads is full.
            var output = new StreamReader(process.StandardOutput!, Encoding.UTF8).ReadToEndAsync(CancellationToken.None);
            var error = new StreamReader(process.StandardError!, Encoding.UTF8).ReadToEndAsync(CancellationToken.None);
            try {
                try {
                    if (input != null)
                        await process.StandardInput!.WriteAsync(Encoding.UTF8.GetBytes(input), cancellationToken).ConfigureAwait(false);
                    process.StandardInput!.Close();
                } catch (IOException) {
                    // git ended without reading it; its exit code says why.
                }
                int exitCode = await process.Exit.WaitAsync(cancellationToken).ConfigureAwait(false);
                return new GitResult(exitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
            } catch (OperationCanceledException) {
                try {
                    process.Kill(entireProcessTree: true);
                } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) {
                    // Already gone.
                }
                // The streams are closed under the readers.
                _ = Task.WhenAll(output, error).ContinueWith(task => task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                throw;
            }
        }
    }

    static Dictionary<string, string> GetEnvironment(bool readOnly, bool mayAsk)
    {
        var environment = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
            environment[(string)variable.Key] = (string?)variable.Value ?? "";
        // Nobody can answer a question of git's in a terminal, or close an editor it opens (":" is git's own no-op editor).
        environment["GIT_TERMINAL_PROMPT"] = "0";
        environment["GIT_EDITOR"] = ":";
        environment["GIT_SEQUENCE_EDITOR"] = ":";
        if (!mayAsk) {
            environment["GCM_INTERACTIVE"] = "never";
            environment["GIT_ASKPASS"] = "";
            environment["SSH_ASKPASS_REQUIRE"] = "never";
        }
        if (readOnly)
            environment["GIT_OPTIONAL_LOCKS"] = "0";
        // Set when the IDE itself was started by a git hook or alias: they would point every command at that repository.
        foreach (string name in (string[])["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_PREFIX"])
            environment.Remove(name);
        return environment;
    }
}
