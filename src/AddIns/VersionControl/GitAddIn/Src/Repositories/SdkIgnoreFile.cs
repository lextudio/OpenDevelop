#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;

namespace ICSharpCode.GitAddIn.Repositories;

/// <summary>The .gitignore of the .NET SDK, as <c>dotnet new gitignore</c> makes it.</summary>
public static class SdkIgnoreFile
{
    /// <summary>Puts the file into the folder. It is made elsewhere first: a global.json of the folder has no say, and a .gitignore that is there is never replaced.</summary>
    /// <param name="sdk">The SDK chosen in the options, or null when there is none.</param>
    /// <returns>Null when it is there, otherwise why the SDK did not give it.</returns>
    public static async Task<string?> CreateAsync(DotNetSdkInfo? sdk, string folder, CancellationToken cancellationToken = default)
    {
        if (sdk?.DotnetExecutablePath == null)
            return Texts.L("NoSdk");
        string? made = null;
        try {
            made = Directory.CreateTempSubdirectory("OpenDevelop-gitignore-").FullName;
            var (exitCode, said) = await RunAsync(sdk, made, cancellationToken).ConfigureAwait(false);
            string file = Path.Combine(made, ".gitignore");
            if (exitCode != 0 || !File.Exists(file))
                return said.Length > 0 ? said : "dotnet new gitignore: " + exitCode;
            File.Copy(file, Path.Combine(folder, ".gitignore"), overwrite: false);
            return null;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or PlatformNotSupportedException) {
            return ex.Message;
        } finally {
            try {
                if (made != null)
                    Directory.Delete(made, true);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // The system empties its folder for temporary files.
            }
        }
    }

    static async Task<(int ExitCode, string Said)> RunAsync(DotNetSdkInfo sdk, string folder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = ChildProcessStarter.Current.Start(new ProgramProcessStart {
            Executable = sdk.DotnetExecutablePath,
            Arguments = ["new", "gitignore", "--output", folder, "--no-update-check"],
            WorkingDirectory = folder,
            Environment = GetEnvironment(sdk),
            Output = ProgramOutput.Separate,
        });
        var output = new StreamReader(process.StandardOutput!, Encoding.UTF8).ReadToEndAsync(CancellationToken.None);
        var error = new StreamReader(process.StandardError!, Encoding.UTF8).ReadToEndAsync(CancellationToken.None);
        try {
            int exitCode = await process.Exit.WaitAsync(cancellationToken).ConfigureAwait(false);
            string problem = (await error.ConfigureAwait(false)).Trim(), text = (await output.ConfigureAwait(false)).Trim();
            return (exitCode, problem.Length > 0 ? problem : text);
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

    static Dictionary<string, string> GetEnvironment(DotNetSdkInfo sdk)
    {
        var environment = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
            environment[(string)variable.Key] = (string?)variable.Value ?? "";
        foreach (var variable in DotNetSdkService.GetEnvironmentVariablesFor(sdk))
            environment[variable.Key] = variable.Value;
        // No greeting, certificate or question to the network, also when this is the first command of the SDK.
        environment["DOTNET_NOLOGO"] = "1";
        environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "1";
        return environment;
    }
}
