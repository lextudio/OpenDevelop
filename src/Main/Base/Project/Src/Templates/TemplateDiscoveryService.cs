#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Edge.Settings;
using Microsoft.TemplateEngine.Edge.Template;
using Microsoft.TemplateEngine.IDE;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;

namespace ICSharpCode.SharpDevelop.Templates
{
    /// <summary>
    /// Discovers installed file/project templates (externals/OpenDevelop/doc/technotes/template-system.md slice 1) via
    /// <c>Microsoft.TemplateEngine.IDE</c>'s <see cref="Bootstrapper"/> — the same high-level
    /// entry point real IDE hosts use (it wraps <c>EngineEnvironmentSettings</c> and registers
    /// the default generator/provider components itself, which is what actually makes the
    /// built-in .NET SDK templates show up — hand-constructing
    /// <c>EngineEnvironmentSettings</c> directly finds nothing without also replicating that
    /// component registration).
    /// </summary>
    public sealed class TemplateDiscoveryService : IDisposable
    {
        // OpenDevelop itself runs on net11, but a newly-created customer project continues to
        // target net10 by default. The SDK template pack determines the default TargetFramework
        // for templates such as Console App, so do not infer this from Environment.Version.
        // Without a .NET 10 runtime such a project would build but not run: ChooseTemplateMajor then
        // takes the newest version the selected SDK can run.
        internal const int DefaultProjectTemplateSdkMajor = 10;

        readonly Bootstrapper _bootstrapper;

        // "opendevelop": purely informational (identifies the calling host to
        // Microsoft.TemplateEngine, e.g. in its own logs).
        public TemplateDiscoveryService()
            : this((IProject?)null)
        {
        }

        /// <param name="project">The project that gets the new files: item templates take its root namespace. Null if there is none.</param>
        /// <param name="targetDirectory">The folder of the new files, which is part of their namespace. Null for the project's own.</param>
        public TemplateDiscoveryService(IProject? project, string? targetDirectory = null)
            : this(project is null ? null : new ProjectBindSource(project, targetDirectory), "opendevelop", ProductPackages)
        {
            ProjectLanguage = project?.Language;
            _project = project as MSBuildBasedProject;
        }

        internal TemplateDiscoveryService(ProjectBindSource? bindSource, string engine, Func<IEnumerable<string>> packages)
            : this(TemplateEngineHost.Create(engine, new ProductTemplatePackages(packages), project: bindSource))
        {
            _bindSource = bindSource;
        }

        readonly MSBuildBasedProject? _project;
        readonly ProjectBindSource? _bindSource;

        /// <summary>Whether the project that gets the new files sets this property to true, such as UseWPF.</summary>
        public bool IsSetInProject(string property) =>
            string.Equals(_project?.GetEvaluatedProperty(property)?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>The language of the project that gets the new files, as templates name it, such as F#. Null without a project.</summary>
        public string? ProjectLanguage { get; }

        public TemplateDiscoveryService(ITemplateEngineHost host)
        {
            if (host is null)
                throw new ArgumentNullException(nameof(host));

            _bootstrapper = new Bootstrapper(host, virtualizeConfiguration: false, loadDefaultComponents: true);
        }

        public void Dispose() => _bootstrapper.Dispose();

        /// <summary>
        /// Discovers all installed templates (slice 1).
        /// </summary>
        public async Task<IReadOnlyList<TemplateSummary>> GetInstalledTemplatesAsync(CancellationToken cancellationToken)
        {
            var templates = await _bootstrapper.GetTemplatesAsync(cancellationToken);
            var runtimes = FindDotnetRoot() is { } root ? RuntimeMajors(root) : new HashSet<int>();

            // SDK previews and servicing installations can coexist in the template engine's
            // package cache. They may expose the same template identity several times, although
            // creation resolves that identity to one current winner. Do the same at our DTO
            // boundary so a project picker never presents indistinguishable duplicate choices.
            // ITemplateInfo.Parameters is deprecated in favour of the template engine's
            // IParameterDefinitionSet/TryGetParameterDefinition, whose shape we have not mapped yet;
            // the cache accessor still returns the same data, so this one call keeps using it until then.
#pragma warning disable CS0618
            var summaries = templates
                .Select(template => new TemplateSummary(
                    template.Identity,
                    template.ShortNameList.FirstOrDefault() ?? template.Identity,
                    // The IDE's own templates can name one of its texts, ${res:...}.
                    StringParser.Parse(template.Name),
                    StringParser.Parse(template.Description),
                    template.TagsCollection ?? new Dictionary<string, string>(),
                    template.GroupIdentity,
                    template.Classifications?.ToArray() ?? Array.Empty<string>(),
                    template.Parameters
                        // The engine lists each tag as an option too; these are no choice of the user.
                        .Where(parameter => !string.Equals(parameter.Name, TemplateSummary.RequiresTag, StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(parameter.Name, TemplateSummary.OpensTag, StringComparison.OrdinalIgnoreCase))
                        .Select(parameter => new TemplateParameterSummary(
                            parameter.Name,
                            string.IsNullOrWhiteSpace(parameter.DisplayName) ? parameter.Name : parameter.DisplayName.Replace("_", string.Empty),
                            parameter.Description,
                            parameter.DataType,
                            parameter.DefaultValue,
                            // The engine's implicit name symbol (a template with a sourceName) comes back from its cache with
                            // IsName false; taken for an option, its default would replace the name the user entered.
                            parameter.IsName || string.Equals(parameter.Name, "name", StringComparison.OrdinalIgnoreCase),
                            parameter.Choices?.ToDictionary(choice => choice.Key,
                                choice => string.IsNullOrWhiteSpace(choice.Value.DisplayName) ? choice.Key : choice.Value.DisplayName,
                                StringComparer.OrdinalIgnoreCase)))
                        .ToArray()) { DefaultName = template.DefaultName })
                .GroupBy(summary => summary.Identity, StringComparer.OrdinalIgnoreCase)
                .Select(group => group
                    .OrderBy(summary => summary.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(summary => summary.ShortName, StringComparer.OrdinalIgnoreCase)
                    .First())
                .OrderBy(summary => summary.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
#pragma warning restore CS0618
            string? itemNamespace = _bindSource?.NamespaceOfNewFiles;
            return WithoutMissingRuntimes(summaries, runtimes).Select(summary => summary.WithRunnableFramework(runtimes).WithNamespace(itemNamespace)).ToArray();
        }

        /// <summary>
        /// Instantiates a template into the specified output directory (slice 2).
        /// </summary>
        /// <param name="template">The template to instantiate (from a previous discovery call).</param>
        /// <param name="name">The name for the template (equivalent to <c>dotnet new &lt;template&gt; --name &lt;name&gt;</c>).</param>
        /// <param name="outputPath">The directory to generate files into.</param>
        /// <param name="parameters">Optional template parameter overrides (key = parameter name, value = parameter value).</param>
        /// <param name="cancellationToken">A cancellation token to cancel the asynchronous operation.</param>
        /// <returns>A <see cref="TemplateInstantiationResult"/> describing success/failure and the generated files.</returns>
        public async Task<TemplateInstantiationResult> InstantiateAsync(
            TemplateSummary template,
            string name,
            string outputPath,
            IReadOnlyDictionary<string, string?>? parameters,
            CancellationToken cancellationToken)
        {
            if (template is null)
                throw new ArgumentNullException(nameof(template));
            if (name is null)
                throw new ArgumentNullException(nameof(name));
            if (outputPath is null)
                throw new ArgumentNullException(nameof(outputPath));

            var info = await FindTemplateAsync(template.Identity, cancellationToken);
            if (info is null)
            {
                return new TemplateInstantiationResult(
                    Success: false,
                    ErrorMessage: $"Template '{template.Identity}' not found.",
                    OutputDirectory: outputPath,
                    PrimaryOutputPaths: Array.Empty<string>());
            }

            var given = new Dictionary<string, string?>(parameters ?? new Dictionary<string, string?>());
            foreach (var option in template.TemplateParameters.Where(p => p.ReplacesDefault))
            {
                // An emptied box asks for no value of its own.
                if (string.IsNullOrWhiteSpace(given.GetValueOrDefault(option.Name)))
                    given[option.Name] = option.DefaultValue;
            }

            // A file name typed whole, such as Widget.cs, would give Widget.cs.cs with the class Widget.cs.
            if (Path.GetExtension(name) is { Length: > 1 } extension)
            {
                var effects = MapResult(await _bootstrapper.GetCreationEffectsAsync(info, name, outputPath, given, baselineName: null, cancellationToken), outputPath);
                if (effects.PrimaryOutputPaths.Any(path => string.Equals(Path.GetFileName(path), name + extension, StringComparison.OrdinalIgnoreCase)))
                    name = Path.GetFileNameWithoutExtension(name);
            }

            var result = await _bootstrapper.CreateAsync(
                info,
                name,
                outputPath,
                given,
                baselineName: null,
                cancellationToken);

            var mapped = MapResult(result, outputPath);
            if (!mapped.Success)
                return mapped;
            if (template.Tags.TryGetValue("type", out var type) && type.Equals("item", StringComparison.OrdinalIgnoreCase))
                ItemClassName.Correct((result.CreationEffects?.FileChanges.Select(change => Path.Combine(mapped.OutputDirectory, change.TargetRelativePath)) ?? [])
                    .Concat(mapped.PrimaryOutputPaths).Distinct(), name);
            // The engine only reports post actions; adding the package references a template relies on is the host's job.
            var postActions = result.CreationResult?.PostActions ?? Array.Empty<IPostAction>();
            mapped = mapped with {
                BuildAction = TemplatePostActions.ParseBuildAction(postActions.Select(a => (a.ActionId, a.Args))),
                Command = TemplatePostActions.ParseCommand(postActions.Select(a => (a.ActionId, a.Args)))
            };
            var references = TemplatePostActions.ParsePackageReferences(postActions.Select(a => (a.ActionId, a.Args)));
            var warnings = await TemplatePostActions.RunAsync(references, mapped.OutputDirectory, cancellationToken);
            return warnings.Count == 0 ? mapped : mapped with { Warnings = warnings };
        }

        /// <summary>
        /// Dry-runs a template instantiation — returns the same result shape as
        /// <see cref="InstantiateAsync"/> but does not generate any files (slice 2).
        /// </summary>
        public async Task<TemplateInstantiationResult> GetCreationEffectsAsync(
            TemplateSummary template,
            string name,
            string outputPath,
            IReadOnlyDictionary<string, string?>? parameters,
            CancellationToken cancellationToken)
        {
            if (template is null)
                throw new ArgumentNullException(nameof(template));
            if (name is null)
                throw new ArgumentNullException(nameof(name));
            if (outputPath is null)
                throw new ArgumentNullException(nameof(outputPath));

            var info = await FindTemplateAsync(template.Identity, cancellationToken);
            if (info is null)
            {
                return new TemplateInstantiationResult(
                    Success: false,
                    ErrorMessage: $"Template '{template.Identity}' not found.",
                    OutputDirectory: outputPath,
                    PrimaryOutputPaths: Array.Empty<string>());
            }

            var result = await _bootstrapper.GetCreationEffectsAsync(
                info,
                name,
                outputPath,
                parameters ?? new Dictionary<string, string?>(),
                baselineName: null,
                cancellationToken);

            return MapResult(result, outputPath);
        }

        /// <summary>
        /// Installs a template package from a folder, NuGet package, or NuGet feed (slice 2).
        /// </summary>
        /// <param name="packageIdentifier">
        /// The template package to install. Supported formats:
        /// <list type="bullet">
        ///   <item><description>Path to a folder containing <c>.template.config/template.json</c></description></item>
        ///   <item><description>Path to a <c>.nupkg</c> file</description></item>
        ///   <item><description>NuGet package ID (e.g. <c>"Microsoft.Maui.Templates"</c>)</description></item>
        /// </list>
        /// </param>
        /// <param name="cancellationToken">A cancellation token to cancel the asynchronous operation.</param>
        /// <returns>True if the package was installed successfully.</returns>
        public Task<bool> InstallTemplatePackageAsync(string packageIdentifier, CancellationToken cancellationToken)
            => InstallTemplatePackageAsync(packageIdentifier, null, cancellationToken);

        /// <summary>As above, naming the package version: a package with only prerelease versions needs one.</summary>
        public async Task<bool> InstallTemplatePackageAsync(string packageIdentifier, string? version, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(packageIdentifier))
                throw new ArgumentException("Package identifier is required.", nameof(packageIdentifier));

            var request = new InstallRequest(packageIdentifier, version);
            var results = await _bootstrapper.InstallTemplatePackagesAsync(
                new[] { request },
                InstallationScope.Global,
                cancellationToken);

            return results.Count > 0 && results[0].Success;
        }

        /// <summary>
        /// The template packages of the .NET SDK (console, classlib, webapi, wpf, winforms, ...), the IDE and its extensions.
        ///
        /// <see cref="Bootstrapper"/> does not find the SDK's itself, despite what its loadDefaultComponents flag suggests: that
        /// flag registers the *components* that can read template packages, not any packages. <c>dotnet new</c> scans the SDK's
        /// own <c>templates/&lt;version&gt;</c> folder too, and a host that does not sees only what the user has installed.
        /// </summary>
        internal static IEnumerable<string> ProductPackages() =>
            EnumerateSdkTemplatePackages().Concat(BundledTemplateFolders()).Concat(ExtensionTemplateFolders());

        /// <summary>
        /// The IDE's own templates (the T4 template and the OpenDevelop extension templates): each folder of
        /// <c>Templates/Bundled</c> beside the application that holds a <c>.template.config/template.json</c>.
        /// </summary>
        public static IEnumerable<string> BundledTemplateFolders()
        {
            var root = Path.Combine(AppContext.BaseDirectory, "Templates", "Bundled");
            return Directory.Exists(root)
                ? Directory.EnumerateDirectories(root).Where(d => File.Exists(Path.Combine(d, ".template.config", "template.json")))
                : Array.Empty<string>();
        }

        /// <summary>
        /// The add-in tree path of the dotnet new template folders OpenDevelop.Extensibility extensions declare
        /// (<c>[Contribution] Templates</c>): Template codons whose <c>path</c> is relative to the add-in's folder.
        /// </summary>
        public const string ExtensionTemplatesPath = "/OpenDevelop/Extensibility/Templates";

        /// <summary>The existing template folders extensions declare under <see cref="ExtensionTemplatesPath"/>.</summary>
        public static IEnumerable<string> ExtensionTemplateFolders()
        {
            ICSharpCode.Core.AddInTreeNode? node;
            try
            {
                node = ICSharpCode.Core.AddInTree.GetTreeNode(ExtensionTemplatesPath, throwOnNotFound: false);
            }
            catch (Exception)
            {
                // No add-in tree (a host or test without one): only the SDK's templates.
                yield break;
            }
            if (node is null)
                yield break;
            foreach (var codon in node.Codons)
            {
                var relative = codon.Properties["path"];
                var addInFile = codon.AddIn?.FileName;
                if (string.IsNullOrEmpty(relative) || string.IsNullOrEmpty(addInFile))
                    continue;
                var folder = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(addInFile)!, relative));
                if (Directory.Exists(folder))
                    yield return folder;
            }
        }

        /// <summary>
        /// The <c>.nupkg</c>s under the SDK's <c>templates/&lt;version&gt;</c> folder that supplies
        /// the default project templates.
        /// </summary>
        static IEnumerable<string> EnumerateSdkTemplatePackages()
        {
            var root = FindDotnetRoot();
            if (root is null)
                return Array.Empty<string>();

            var templatesRoot = Path.Combine(root, "templates");
            if (!Directory.Exists(templatesRoot))
                return Array.Empty<string>();

            // One folder per installed runtime (8.0.20, 9.0.9, 10.0.4, ...). Installing every one
            // lets an older pack win for the same template identity: on GitHub's macOS image, which
            // keeps several SDKs side by side, Console App can then target an arbitrary old TFM.
            // Take the newest pack of one version instead, see ChooseTemplateMajor. If there is none, retain
            // the existing graceful fallback instead of leaving the picker empty.
            var folders = Directory.EnumerateDirectories(templatesRoot).ToArray();
            var versions = folders
                .Select(d => (Path: d, Version: ParseTemplateFolderVersion(Path.GetFileName(d))))
                .Where(f => f.Version.Version is not null)
                .ToArray();
            var major = ChooseTemplateMajor(versions.Select(f => f.Version.Version!.Major), RuntimeMajors(root));
            var preferred = versions
                .Where(f => f.Version.Version!.Major == major)
                .OrderBy(f => f.Version.IsRelease)
                .ThenBy(f => f.Version.Version)
                .Select(f => f.Path)
                .LastOrDefault();
            return (preferred is null ? folders : new[] { preferred })
                .SelectMany(d => Directory.EnumerateFiles(d, "*.nupkg"));
        }

        /// <summary>
        /// The .NET version whose templates New Project offers: net10, OpenDevelop's compatibility baseline, if the SDK has
        /// its runtime, else the newest version it can run. An SDK update leaves the template folders of older versions
        /// behind, so a folder alone does not say that its projects run. Null if no templates fit.
        /// </summary>
        internal static int? ChooseTemplateMajor(IEnumerable<int> templateMajors, IReadOnlySet<int> runtimeMajors)
        {
            var usable = templateMajors.Where(m => runtimeMajors.Count == 0 || runtimeMajors.Contains(m)).ToHashSet();
            return usable.Contains(DefaultProjectTemplateSdkMajor) ? DefaultProjectTemplateSdkMajor
                : usable.Count > 0 ? usable.Max() : null;
        }

        /// <summary>The major versions of the .NET runtimes installed in <paramref name="dotnetRoot"/>; empty if it has no such folder.</summary>
        internal static IReadOnlySet<int> RuntimeMajors(string dotnetRoot)
        {
            var runtimes = Path.Combine(dotnetRoot, "shared", "Microsoft.NETCore.App");
            return Directory.Exists(runtimes)
                ? Directory.EnumerateDirectories(runtimes)
                    .Select(d => ParseTemplateFolderVersion(Path.GetFileName(d)).Version?.Major)
                    .OfType<int>().ToHashSet()
                : new HashSet<int>();
        }

        /// <summary>
        /// Leaves out the SDK's templates (Microsoft.Common.Console.CSharp.10.0) for a .NET version without an installed runtime
        /// when the same template is there for one that has it: the engine's store keeps every pack that was ever registered.
        /// A template with no such counterpart stays, and so do all that the user installed.
        /// </summary>
        internal static IReadOnlyList<TemplateSummary> WithoutMissingRuntimes(IReadOnlyList<TemplateSummary> templates, IReadOnlySet<int> runtimeMajors)
        {
            bool Runs(TemplateSummary t) => t.DotNetVersion is int version && runtimeMajors.Contains(version);
            string Key(TemplateSummary t) => t.GroupIdentity + "|" + t.Language;
            var running = templates.Where(t => t.GroupIdentity is not null && Runs(t)).Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return templates.Where(t => Runs(t) || !running.Contains(Key(t)) || !SdkTemplateIdentity.IsMatch(t.Identity)).ToArray();
        }

        static readonly Regex SdkTemplateIdentity = new(@"^(Microsoft\.(Common|Web|Test|Grpc|McpServer|Worker)|NUnit3\.DotNetNew\.Template)\..+\.\d+\.0$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Parses a template folder name such as <c>10.0.4</c> or <c>10.0.0-rc.2.25502.107</c>.</summary>
        static (Version? Version, bool IsRelease) ParseTemplateFolderVersion(string name)
        {
            var dash = name.IndexOf('-');
            return Version.TryParse(dash < 0 ? name : name.Substring(0, dash), out var version)
                ? (version, dash < 0)
                : (null, false);
        }

        /// <summary>
        /// The directory holding the SDK's shared folders (<c>sdk</c>, <c>templates</c>, ...).
        /// The SDK the IDE builds with (Tools > Options > .NET SDK) decides. Without one, DOTNET_ROOT
        /// wins when set; otherwise this walks up from the runtime directory, which
        /// sits at <c>&lt;root&gt;/shared/Microsoft.NETCore.App/&lt;version&gt;</c>. Deriving it
        /// from the process path does not work for a host launched by anything other than
        /// <c>dotnet</c>, and on Homebrew the <c>dotnet</c> on PATH is a symlink into
        /// <c>libexec</c>, so the resolved runtime location is the dependable anchor.
        /// </summary>
        static string? FindDotnetRoot()
        {
            try
            {
                if (DotNetSdkService.ResolveEffectiveSdk()?.RootPath is { Length: > 0 } selected)
                    return selected;
            }
            catch (Exception)
            {
                // No property service (a host or test without the IDE's services).
            }

            var fromEnvironment = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            if (!string.IsNullOrEmpty(fromEnvironment) && Directory.Exists(fromEnvironment))
                return fromEnvironment;

            var directory = new DirectoryInfo(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory());
            for (var i = 0; i < 3 && directory is not null; i++)
                directory = directory.Parent;

            return directory?.Exists == true ? directory.FullName : null;
        }

        async Task<ITemplateInfo?> FindTemplateAsync(string identity, CancellationToken cancellationToken)
        {
            var templates = await _bootstrapper.GetTemplatesAsync(cancellationToken);
            return templates.FirstOrDefault(t => t.Identity == identity);
        }

        static TemplateInstantiationResult MapResult(ITemplateCreationResult result, string fallbackOutputPath)
        {
            var outputDir = result.OutputBaseDirectory ?? fallbackOutputPath;

            // Primary outputs come from the actual creation result, or from the dry-run
            // effects (which are created prior to instantiation and preserved in the result).
            var primaryOutputs = result.CreationResult?.PrimaryOutputs
                ?? result.CreationEffects?.CreationResult?.PrimaryOutputs;

            var paths = primaryOutputs?
                .Select(p => Path.GetFullPath(Path.Combine(outputDir, p.Path)))
                .ToArray() ?? Array.Empty<string>();

            return new TemplateInstantiationResult(
                Success: result.Status == CreationResultStatus.Success,
                ErrorMessage: result.ErrorMessage,
                OutputDirectory: outputDir,
                PrimaryOutputPaths: paths);
        }
    }
}
