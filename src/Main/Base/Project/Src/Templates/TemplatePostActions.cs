#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop.Project.Sdk;

namespace ICSharpCode.SharpDevelop.Templates
{
    /// <summary>One "add a package reference" post action of a template.</summary>
    public sealed record PackageReferenceRequest(string Package, string? Version, string Extension);

    /// <summary>A command of an extension, by the identity in its manifest and the full name of the class.</summary>
    public sealed record ExtensionCommandRequest(string AddIn, string Command);

    /// <summary>
    /// The template engine only reports a template's post actions; the host runs them (<c>dotnet new</c> does). The official
    /// WinUI templates leave Microsoft.WindowsAppSDK and its build tools out of the project file and add them as
    /// "add reference" post actions that pin the latest stable version, so a project created without them does not build.
    /// Only that one action and the IDE's own <see cref="SetBuildActionId"/> and <see cref="RunCommandId"/> are supported; others (open a file, run a script) are ignored.
    /// </summary>
    public static class TemplatePostActions
    {
        /// <summary>The engine's id of the "add a project, package or file reference" post action.</summary>
        public static readonly Guid AddReferenceActionId = new Guid("B17581D1-C5C9-4489-8F0A-004BE667B814");

        /// <summary>
        /// The IDE's own post action for item templates: the argument <c>itemType</c> is the build action of the primary outputs, such
        /// as EmbeddedResource for a .xaml that a WPF project would compile as a Page. <c>dotnet new</c> does not know the action
        /// and shows its manual instructions.
        /// </summary>
        public static readonly Guid SetBuildActionId = new Guid("C2A0E5B4-7E0B-4C47-8B0A-6B0F4D1E93A7");

        /// <summary>The build action the post actions of an item template ask for, or null.</summary>
        public static string? ParseBuildAction(IEnumerable<(Guid ActionId, IReadOnlyDictionary<string, string> Args)> actions) =>
            actions.Where(action => action.ActionId == SetBuildActionId)
                .Select(action => action.Args.TryGetValue("itemType", out var itemType) ? itemType.Trim() : "")
                .FirstOrDefault(itemType => itemType.Length > 0);

        /// <summary>
        /// The IDE's own post action for item templates of an extension: the arguments <c>addIn</c> and <c>command</c> name an extension and its
        /// command, which runs when the new file is open and active, to add it to a project that the IDE itself does not know for example.
        /// </summary>
        public static readonly Guid RunCommandId = new Guid("6F0B8E0B-3C0D-4B0E-9B57-7D1C2E5A9F34");

        /// <summary>The command the post actions of an item template ask for, or null.</summary>
        public static ExtensionCommandRequest? ParseCommand(IEnumerable<(Guid ActionId, IReadOnlyDictionary<string, string> Args)> actions) =>
            actions.Where(action => action.ActionId == RunCommandId)
                .Select(action => action.Args.TryGetValue("addIn", out var addIn) && action.Args.TryGetValue("command", out var command)
                    ? new ExtensionCommandRequest(addIn.Trim(), command.Trim()) : null)
                .FirstOrDefault(request => request is not null);

        public static IReadOnlyList<PackageReferenceRequest> ParsePackageReferences(IEnumerable<(Guid ActionId, IReadOnlyDictionary<string, string> Args)> actions)
        {
            var result = new List<PackageReferenceRequest>();
            foreach (var (id, args) in actions)
            {
                if (id != AddReferenceActionId)
                    continue;
                if (!args.TryGetValue("referenceType", out var type) || !type.Equals("package", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!args.TryGetValue("reference", out var package) || string.IsNullOrWhiteSpace(package))
                    continue;
                args.TryGetValue("version", out var version);
                // A "*" asks for the latest stable version, which `dotnet add package` picks without one.
                if (string.IsNullOrWhiteSpace(version) || version == "*")
                    version = null;
                args.TryGetValue("projectFileExtensions", out var extensions);
                string extension = (extensions ?? ".csproj").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? ".csproj";
                result.Add(new PackageReferenceRequest(package.Trim(), version, extension));
            }
            return result;
        }

        /// <summary>The arguments of <c>dotnet</c> that add the reference to <paramref name="projectFile"/>.</summary>
        public static IReadOnlyList<string> BuildAddPackageArguments(string projectFile, PackageReferenceRequest request)
        {
            var arguments = new List<string> { "add", projectFile, "package", request.Package };
            if (request.Version != null)
            {
                arguments.Add("--version");
                arguments.Add(request.Version);
            }
            return arguments;
        }

        /// <summary>
        /// Runs the package references with the SDK selected in Tools > Options (never the host's inherited one). A failure does
        /// not fail the creation, as with <c>continueOnError</c>; the returned lines say what did not work.
        /// </summary>
        public static async Task<IReadOnlyList<string>> RunAsync(
            IReadOnlyList<PackageReferenceRequest> requests, string outputDirectory, CancellationToken cancellationToken)
        {
            var problems = new List<string>();
            if (requests.Count == 0)
                return problems;
            var sdk = DotNetSdkService.ResolveEffectiveSdk();
            if (sdk?.DotnetExecutablePath == null)
            {
                problems.Add("No .NET SDK is available to add " + string.Join(", ", requests.Select(r => r.Package)) + ".");
                return problems;
            }
            foreach (var request in requests)
            {
                string? project = Directory.EnumerateFiles(outputDirectory, "*" + request.Extension, SearchOption.AllDirectories).FirstOrDefault();
                if (project == null)
                {
                    problems.Add("No " + request.Extension + " file to add " + request.Package + " to.");
                    continue;
                }
                var psi = new ProcessStartInfo(sdk.DotnetExecutablePath)
                {
                    WorkingDirectory = Path.GetDirectoryName(project)!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var argument in BuildAddPackageArguments(project, request))
                    psi.ArgumentList.Add(argument);
                foreach (var pair in DotNetSdkService.GetEnvironmentVariablesFor(sdk))
                    psi.Environment[pair.Key] = pair.Value;
                psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
                using var process = Process.Start(psi);
                if (process == null)
                {
                    problems.Add("Could not start dotnet to add " + request.Package + ".");
                    continue;
                }
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                if (process.ExitCode != 0)
                    problems.Add("dotnet add package " + request.Package + " failed: " + ((await error).Trim() + " " + (await output).Trim()).Trim());
            }
            return problems;
        }
    }
}
