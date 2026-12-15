#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.TemplateEngine.Abstractions;
using Microsoft.TemplateEngine.Abstractions.Installer;
using Microsoft.TemplateEngine.Edge.Settings;
using Microsoft.TemplateEngine.Edge.Template;
using Microsoft.TemplateEngine.IDE;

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
        internal const int DefaultProjectTemplateSdkMajor = 10;

        readonly Bootstrapper _bootstrapper;

        // "opendevelop": purely informational (identifies the calling host to
        // Microsoft.TemplateEngine, e.g. in its own logs).
        public TemplateDiscoveryService()
            : this(TemplateEngineHost.Create(
                "opendevelop"
            ))
        {
        }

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
            await EnsureSdkBundledTemplatesInstalledAsync(cancellationToken);
            var templates = await _bootstrapper.GetTemplatesAsync(cancellationToken);

            // SDK previews and servicing installations can coexist in the template engine's
            // package cache. They may expose the same template identity several times, although
            // creation resolves that identity to one current winner. Do the same at our DTO
            // boundary so a project picker never presents indistinguishable duplicate choices.
            // ITemplateInfo.Parameters is deprecated in favour of the template engine's
            // IParameterDefinitionSet/TryGetParameterDefinition, whose shape we have not mapped yet;
            // the cache accessor still returns the same data, so this one call keeps using it until then.
#pragma warning disable CS0618
            return templates
                .Select(template => new TemplateSummary(
                    template.Identity,
                    template.ShortNameList.FirstOrDefault() ?? template.Identity,
                    template.Name,
                    template.Description,
                    template.TagsCollection ?? new Dictionary<string, string>(),
                    template.GroupIdentity,
                    template.Classifications?.ToArray() ?? Array.Empty<string>(),
                    template.Parameters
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
                        .ToArray()))
                .GroupBy(summary => summary.Identity, StringComparer.OrdinalIgnoreCase)
                .Select(group => group
                    .OrderBy(summary => summary.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(summary => summary.ShortName, StringComparer.OrdinalIgnoreCase)
                    .First())
                .OrderBy(summary => summary.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
#pragma warning restore CS0618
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

            var result = await _bootstrapper.CreateAsync(
                info,
                name,
                outputPath,
                parameters ?? new Dictionary<string, string?>(),
                baselineName: null,
                cancellationToken);

            var mapped = MapResult(result, outputPath);
            if (!mapped.Success)
                return mapped;
            // The engine only reports post actions; adding the package references a template relies on is the host's job.
            var postActions = result.CreationResult?.PostActions ?? Array.Empty<IPostAction>();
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

        bool _sdkTemplatesChecked;

        /// <summary>
        /// Registers the template packages bundled with the .NET SDK (console, classlib, webapi,
        /// wpf, winforms, ...) into this host's settings store.
        ///
        /// This is NOT done by <see cref="Bootstrapper"/>, despite what the loadDefaultComponents
        /// flag suggests: that flag registers the *components* that can read template packages, not
        /// any packages. <c>dotnet new</c> gets the built-ins by scanning the SDK's own
        /// <c>templates/&lt;version&gt;</c> folder, and a host that does not do the same sees only
        /// whatever the user explicitly installed. The symptom is badly misleading - discovery
        /// succeeds and returns a plausible list (here: 42 templates, all Avalonia/MAUI/macOS from
        /// past explicit installs) with every Microsoft template silently absent, so a New Project
        /// dialog looks populated while missing its entire default catalogue.
        ///
        /// Idempotent and cheap after the first call: the engine skips packages already present in
        /// the store, and this only re-scans once per instance. Failures are deliberately
        /// swallowed - a missing or unreadable SDK template folder must degrade to "only the
        /// user's own templates", never break discovery outright.
        /// </summary>
        async Task EnsureSdkBundledTemplatesInstalledAsync(CancellationToken cancellationToken)
        {
            if (_sdkTemplatesChecked)
                return;
            _sdkTemplatesChecked = true;

            try
            {
                var packages = EnumerateSdkTemplatePackages().Concat(BundledTemplateFolders()).Concat(ExtensionTemplateFolders()).ToArray();
                if (packages.Length == 0)
                    return;

                await _bootstrapper.InstallTemplatePackagesAsync(
                    packages.Select(p => new InstallRequest(p)).ToArray(),
                    InstallationScope.Global,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // See above: discovery must still return the user's own templates.
            }
        }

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
            // Prefer the newest net10 pack, because its template defaults are OpenDevelop's
            // compatibility baseline even though the IDE process itself is net11. If net10 is not
            // installed, retain the existing graceful fallback instead of leaving the picker empty.
            var folders = Directory.EnumerateDirectories(templatesRoot).ToArray();
            var preferred = folders
                .Select(d => (Path: d, Version: ParseTemplateFolderVersion(Path.GetFileName(d))))
                .Where(f => f.Version.Version?.Major == DefaultProjectTemplateSdkMajor)
                .OrderBy(f => f.Version.IsRelease)
                .ThenBy(f => f.Version.Version)
                .Select(f => f.Path)
                .LastOrDefault();
            return (preferred is null ? folders : new[] { preferred })
                .SelectMany(d => Directory.EnumerateFiles(d, "*.nupkg"));
        }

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
        /// DOTNET_ROOT wins when set; otherwise this walks up from the runtime directory, which
        /// sits at <c>&lt;root&gt;/shared/Microsoft.NETCore.App/&lt;version&gt;</c>. Deriving it
        /// from the process path does not work for a host launched by anything other than
        /// <c>dotnet</c>, and on Homebrew the <c>dotnet</c> on PATH is a symlink into
        /// <c>libexec</c>, so the resolved runtime location is the dependable anchor.
        /// </summary>
        static string? FindDotnetRoot()
        {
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
