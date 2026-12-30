#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
    public static class LanguageServiceProjectSnapshotFactory
    {

        public static IReadOnlyList<LanguageServiceProjectSnapshot> FromSolution(ISolution solution)
        {
            if (solution is null)
                throw new ArgumentNullException(nameof(solution));
            return FromProjects(solution.Projects.ToArray(), solution.Directory.ToString());
        }

        /// <summary>The snapshots of some projects of one solution, built as <see cref="FromSolution"/> builds them all.</summary>
        public static IReadOnlyList<LanguageServiceProjectSnapshot> FromProjects(IReadOnlyList<IProject> projects, string? solutionDirectory)
        {
            if (projects is null)
                throw new ArgumentNullException(nameof(projects));
            projects = Analysed(projects).ToArray();

            // Most of the time per project is MSBuild's ResolveReferences in a child dotnet
            // process (ReferenceResolutionCache misses, and every project whose resolution fails).
            // Those children are independent, so run a few projects at once; the in-process
            // evaluation reads still serialize on MSBuildInternals' lock. Ordered, so the push
            // order (and with it which project becomes ready first) is unchanged.
            batchedReferencePaths.Value = ResolveReferencePathsInOneProcess(projects);
            try
            {
                return projects
                .AsParallel()
                .AsOrdered()
                .WithDegreeOfParallelism(Math.Max(1, Math.Min(4, Environment.ProcessorCount)))
                .SelectMany(FromProjectAllTargetFrameworks)
                .Select(snapshot => snapshot.WithSolutionDirectory(solutionDirectory))
                .ToArray();
            }
            finally
            {
                batchedReferencePaths.Value = null;
            }
        }

        /// <summary>
        /// The projects the Roslyn host gets: not a C++ project, and not one that is unloaded, missing or cannot be read. It would be an
        /// empty C# project with the name of its built assembly, which hides that assembly from the projects that refer to it (CS1704).
        /// </summary>
        internal static IEnumerable<IProject> Analysed(IEnumerable<IProject> projects)
            => projects.Where(project => project is not (MSBuildBasedProject { IsBuiltByDotNet: false } or UnloadedProject or MissingProject or ErrorProject));

        /// <summary>Whether a project of the solution refers to one the host does not get: a build changes what is known of that one.</summary>
        internal static bool RefersToBuiltAssemblies(ISolution solution)
        {
            var analysed = Analysed(solution.Projects).ToList();
            var files = analysed.Select(project => project.FileName.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return analysed.SelectMany(project => project.GetItemsOfType(ItemType.ProjectReference))
                .Any(item => item.FileName?.ToString() is { Length: > 0 } file && !files.Contains(file));
        }

        /// <summary>
        /// The project references without those to projects the host does not get (<see cref="Analysed"/>) and to projects outside the solution; their
        /// built assemblies stay among the references. The host would wait for such a project for ever, and every project that refers to
        /// it, also indirectly, would count as still loading.
        /// </summary>
        internal static string[] AnalysedReferences(ISolution? solution, string[] projectReferences)
        {
            if (projectReferences.Length == 0 || solution is null)
                return projectReferences;
            var analysed = Analysed(solution.Projects).Select(project => project.FileName.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return projectReferences.All(analysed.Contains) ? projectReferences : projectReferences.Where(analysed.Contains).ToArray();
        }

        /// <summary>
        /// References resolved ahead of the per-project snapshots by one MSBuild process for every
        /// project that misses the reference cache (IBatchAssemblyReferenceResolver), consumed by
        /// <see cref="ResolveReferencePaths"/>. AsyncLocal so it reaches FromSolution's PLINQ workers
        /// and nothing else.
        /// </summary>
        static readonly System.Threading.AsyncLocal<IReadOnlyDictionary<MSBuildBasedProject, IReadOnlyList<string>>?> batchedReferencePaths = new();

        static IReadOnlyDictionary<MSBuildBasedProject, IReadOnlyList<string>>? ResolveReferencePathsInOneProcess(IReadOnlyList<IProject> projects)
        {
            if (SD.GetService<IMSBuildEngine>() is not IBatchAssemblyReferenceResolver resolver)
                return null;
            // Only what FromProject would resolve itself: single-target MSBuild projects whose
            // resolution is not already cached. Multi-targeted ones evaluate per TFM instead.
            var misses = projects
                .OfType<MSBuildBasedProject>()
                .Where(project => GetTargetFrameworks(project).Count <= 1)
                // These are asked for more than references, one by one (WorkloadEvaluation).
                .Where(project => !WorkloadEvaluation.AppliesTo(project, null))
                .Where(project => ReferenceResolutionCache.Fingerprint(project) is not { } fingerprint
                                  || ReferenceResolutionCache.Peek(project, fingerprint) is null)
                .ToList();
            if (misses.Count < 2)
                return null; // one project: a batch is no cheaper than resolving it directly
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var resolved = resolver.ResolveAssemblyReferencePaths(misses);
            ICSharpCode.Core.LoggingService.Info($"LanguageServiceProjectSnapshot: resolved references of {resolved.Count}/{misses.Count} projects in one MSBuild process in {watch.ElapsedMilliseconds} ms.");
            return resolved;
        }

        /// <summary>Identifies one snapshot (a project, or one TFM of a multi-targeted project).</summary>
        public static string SnapshotKey(LanguageServiceProjectSnapshot snapshot) =>
            SnapshotKey(snapshot.ProjectFileName, snapshot.TargetFramework);

        static string SnapshotKey(string projectFileName, string? targetFramework) =>
            projectFileName.ToUpperInvariant() + "|" + targetFramework;

        /// <summary>The keys <see cref="FromSolution"/> would produce, read from the projects'
        /// existing evaluation without building any snapshot.</summary>
        public static ISet<string> CurrentSnapshotKeys(ISolution solution)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var project in Analysed(solution.Projects))
            {
                var targetFrameworks = GetTargetFrameworks(project);
                if (targetFrameworks.Count <= 1)
                    keys.Add(SnapshotKey(project.FileName.ToString(), null));
                else
                    foreach (var targetFramework in targetFrameworks)
                        keys.Add(SnapshotKey(project.FileName.ToString(), targetFramework));
            }
            return keys;
        }

        /// <summary>
        /// The snapshots <see cref="FromSolution"/> produced the last time this solution was opened,
        /// or null. Opening pushes these to the Roslyn host at once, so the language service is
        /// usable before the fresh snapshots are built; the fresh ones then replace whichever
        /// differ (C# Dev Kit's "every load after the first is served from the cache",
        /// doc/technotes/fast-mode.md). They can be stale for those seconds, never afterwards.
        /// </summary>
        public static IReadOnlyList<LanguageServiceProjectSnapshot>? TryLoadSolutionSnapshots(ISolution solution)
        {
            var path = SolutionSnapshotsPath(solution);
            try
            {
                if (path is null || !File.Exists(path))
                    return null;
                var snapshots = JsonSerializer.Deserialize<LanguageServiceProjectSnapshot[]>(File.ReadAllText(path));
                // Pushing a snapshot that names a deleted document breaks that project's outline
                // until the fresh one replaces it; leave such a project to the fresh snapshot.
                return snapshots?.Where(snapshot => snapshot.DocumentFileNames.All(File.Exists)).ToArray();
            }
            catch (Exception ex)
            {
                ICSharpCode.Core.LoggingService.Warn($"LanguageServiceProjectSnapshot: ignoring unreadable solution snapshot cache '{path}'. {ex.Message}");
                return null;
            }
        }

        public static void SaveSolutionSnapshots(ISolution solution, IReadOnlyList<LanguageServiceProjectSnapshot> snapshots)
        {
            var path = SolutionSnapshotsPath(solution);
            if (path is null)
                return;
            try
            {
                SolutionCacheFolder.CreateFor(path);
                var temporary = path + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(snapshots));
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception ex)
            {
                ICSharpCode.Core.LoggingService.Warn($"LanguageServiceProjectSnapshot: failed to write the solution snapshot cache '{path}'. {ex.Message}");
            }
        }

        // The version changes when a snapshot without a new field would be analysed wrongly (v2: OutputType, v3: GeneratedFileNames, v4: CompilerFeatures and Razor, v5: VisualBasicOptions,
        // v6: no references to projects outside the solution).
        static string? SolutionSnapshotsPath(ISolution solution)
        {
            var solutionFile = solution?.FileName?.ToString();
            if (solutionFile is null)
                return null;
            var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFileName(solutionFile).ToUpperInvariant())));
            return Path.Combine(Path.GetDirectoryName(solutionFile)!, ".od", "roslyn-solution-snapshots", "v6-" + name + ".json");
        }

        /// <summary>
        /// Returns one snapshot per declared TFM for a multi-targeted project (externals/OpenDevelop/doc/technotes/language-services.md
        /// §4 slice 4), or a single snapshot (<see cref="TargetFramework"/> = <see langword="null"/>)
        /// for a single-targeted (or unrecognized) project.
        /// </summary>
        public static IReadOnlyList<LanguageServiceProjectSnapshot> FromProjectAllTargetFrameworks(IProject project)
        {
            if (project is null)
                throw new ArgumentNullException(nameof(project));

            var targetFrameworks = GetTargetFrameworks(project);
            var snapshots = targetFrameworks.Count <= 1
                ? new[] { FromProject(project) }
                : targetFrameworks.Select(targetFramework => FromProject(project, targetFramework)).ToArray();
            return snapshots.Select(snapshot => snapshot.WithSolutionDirectory(project.ParentSolution?.Directory.ToString())).ToArray();
        }

        /// <summary>
        /// All TFMs a project declares (from evaluated <c>TargetFrameworks</c>, or a single-element
        /// list from evaluated <c>TargetFramework</c> for a single-targeted project).
        /// </summary>
        public static IReadOnlyList<string> GetTargetFrameworks(IProject project)
        {
            if (project is null)
                throw new ArgumentNullException(nameof(project));

            var msbuildProject = project as MSBuildBasedProject;
            var multiTargeted = msbuildProject?.GetEvaluatedProperty("TargetFrameworks");
            if (!string.IsNullOrWhiteSpace(multiTargeted))
                return SplitProperty(multiTargeted).ToArray();

            var singleTarget = msbuildProject?.GetEvaluatedProperty("TargetFramework");
            return string.IsNullOrWhiteSpace(singleTarget) ? Array.Empty<string>() : new[] { singleTarget };
        }

        public static LanguageServiceProjectSnapshot FromProject(IProject project) => FromProject(project, targetFramework: null);

        /// <summary>
        /// Builds a snapshot for one TFM slice of a multi-targeted project. When
        /// <paramref name="targetFramework"/> is given, item lists and properties are read from a
        /// dedicated <see cref="Microsoft.Build.Evaluation.Project"/> re-evaluated with the
        /// <c>TargetFramework</c> global property pinned to that value — the project's own
        /// <see cref="MSBuildBasedProject"/> evaluation is TFM-agnostic (it's the project-wide,
        /// "outer build" evaluation), so a real per-TFM slice needs its own evaluation rather than
        /// reusing that one. Falls back to the project-wide (unsliced) snapshot if re-evaluation
        /// fails, so a single bad TFM doesn't take down language services for the others.
        /// </summary>
        public static LanguageServiceProjectSnapshot FromProject(IProject project, string? targetFramework)
        {
            var snapshot = Evaluate(project, targetFramework);
            RazorCompilerOptions.Ensure(project, snapshot);
            return snapshot;
        }

        static LanguageServiceProjectSnapshot Evaluate(IProject project, string? targetFramework)
        {
            if (project is null)
                throw new ArgumentNullException(nameof(project));

            var projectFileName = project.FileName.ToString();
            var language = string.Equals(Path.GetExtension(projectFileName), ".vbproj", StringComparison.OrdinalIgnoreCase)
                ? "Visual Basic"
                : "C#";

            if (!string.IsNullOrWhiteSpace(targetFramework))
            {
                var sliced = TryEvaluateForTargetFramework(project, projectFileName, language, targetFramework);
                if (sliced is not null)
                    return sliced;
            }

            var msbuildProject = project as MSBuildBasedProject;

            var documents = GetCompileDocumentPaths(project, msbuildProject);

            // Declared <Reference> items PLUS whatever MSBuild's ResolveReferences target resolves.
            //
            // The declared items alone are close to nothing for an SDK-style project: a
            // <PackageReference> only becomes a concrete assembly path after RAR runs, so a project
            // whose dependencies all come from NuGet contributed no references at all here. Roslyn
            // then fell back to the host runtime's trusted platform assemblies
            // (RoslynWorkspaceHelper.GetMetadataReferences) and compiled against ~3 references -
            // measured on tests/fixtures/SampleTestProject, where every xunit type was reported as
            // CS0246 and every symbol query over the project answered "found nothing" rather than
            // failing. Both sources are unioned rather than one replacing the other: a hand-written
            // <Reference HintPath="..."/> to a loose assembly is still legitimate, and RAR does not
            // always run (an unrestored project resolves nothing and must degrade to the old
            // behaviour, not to an exception).
            var references = project.GetItemsOfType(ItemType.Reference)
                .Select(GetReferenceHintPath)
                .Concat(ResolveReferencePaths(project))
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var projectReferences = project.GetItemsOfType(ItemType.ProjectReference)
                .Select(item => item.FileName?.ToString())
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            // Declared <Analyzer> items plus what reference resolution resolved (package analyzers and
            // source generators exist only after ResolvePackageAssets); SDK code-quality rules are optional.
            var analyzers = !WorkspaceTrust.IsAllowed(TrustCapability.LoadAnalyzers) ? Array.Empty<string>() : ResolvedAnalyzerPaths.Filter(project.GetItemsOfType(new ItemType("Analyzer"))
                    .Select(item => item.FileName?.ToString())
                    .Concat(ResolvedAnalyzerPaths.TryGet(projectFileName) ?? Array.Empty<string>())
                    .Concat(RazorGenerators(msbuildProject is null ? null : msbuildProject.GetEvaluatedProperty))
                    .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    .Cast<string>())
                .ToArray();

            // Source-generator inputs (XAML for the XAML source generator). Without them the host's
            // generators produce nothing, so its compilation lacks every generated member and a
            // Hot Reload delta for an edited XAML file cannot be computed.
            // An XSG project's pages reach the compiler through an OpenAvalon.Sdk target (they are AdditionalFiles
            // only while CoreCompile runs), so the evaluated project names them as Page/ApplicationDefinition.
            var usesXamlSourceGenerator = UsesXamlSourceGenerator(msbuildProject?.GetEvaluatedProperty(XamlSourceGeneratorProperty));
            var additionalFiles = project.GetItemsOfType(new ItemType("AdditionalFiles"))
                .Concat(usesXamlSourceGenerator
                    ? project.GetItemsOfType(new ItemType("ApplicationDefinition")).Concat(project.GetItemsOfType(new ItemType("Page")))
                    : Enumerable.Empty<ProjectItem>())
                .Select(item => item.FileName?.ToString())
                .Concat(msbuildProject is null || !UsesRazorSourceGenerator(msbuildProject.GetEvaluatedProperty) ? Enumerable.Empty<string?>()
                    : msbuildProject.GetEvaluatedProjectItems()
                        .Where(item => IsRazorItem(item.ItemType, item.EvaluatedInclude))
                        .Select(item => ResolveFullPath(Path.GetDirectoryName(projectFileName)!, item.EvaluatedInclude)))
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            (references, projectReferences) = ReferSourceProjects(projectFileName, references, AnalysedReferences(project.ParentSolution, projectReferences), SolutionOutputs(project));
            var winUI = msbuildProject is not null && (IsTrue(msbuildProject.GetEvaluatedProperty("UseWinUI"))
                || Xaml.XamlFrameworkDetector.DetectProjectFile(projectFileName).Kind == Xaml.XamlFrameworkKind.WinUI);

            var evaluatedItems = msbuildProject?.GetEvaluatedProjectItems().ToLookup(item => item.ItemType, StringComparer.OrdinalIgnoreCase);
            Func<string, string?> platformProperty = name => msbuildProject?.GetEvaluatedProperty(name);
            Func<string, IEnumerable<(string Include, Func<string, string?> Metadata)>> platformItems = type => evaluatedItems is null
                ? Enumerable.Empty<(string, Func<string, string?>)>() : evaluatedItems[type].Select(item => (item.EvaluatedInclude, (Func<string, string?>)item.GetMetadata));
            // Recorded by the reference resolution above.
            if (WorkloadEvaluation.TryGet(projectFileName, null) is { } workload)
                (platformProperty, platformItems) = (workload.Over(platformProperty), workload.Over(platformItems));
            var implicitDefines = msbuildProject is null ? Array.Empty<string>() : ImplicitDefineConstants.Get(platformProperty, platformItems);

            return new LanguageServiceProjectSnapshot(
                projectFileName,
                language,
                documents,
                references,
                projectReferences,
                SplitProperty(platformProperty("DefineConstants")).Union(implicitDefines).ToArray(),
                NullIfEmpty(msbuildProject?.GetEvaluatedProperty("LangVersion")),
                NullIfEmpty(msbuildProject?.GetEvaluatedProperty("Nullable")),
                NullIfEmpty(targetFramework),
                analyzers,
                additionalFiles)
            {
                AnalyzerConfigFileNames = msbuildProject is null ? Array.Empty<string>() : msbuildProject.GetEvaluatedProjectItems()
                    .Where(item => string.Equals(item.ItemType, "GlobalAnalyzerConfigFiles", StringComparison.OrdinalIgnoreCase) || string.Equals(item.ItemType, "EditorConfigFiles", StringComparison.OrdinalIgnoreCase))
                    .Select(item => ResolveFullPath(Path.GetDirectoryName(projectFileName)!, item.EvaluatedInclude)).Where(File.Exists)
                    .Concat(RazorEditorConfig(projectFileName, msbuildProject.GetEvaluatedProperty)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                CompilerFeatures = CompilerFeatures(msbuildProject is null ? null : msbuildProject.GetEvaluatedProperty),
                VisualBasicOptions = msbuildProject is null ? new Dictionary<string, string>() : VisualBasicOptions(language, msbuildProject.GetEvaluatedProperty,
                    msbuildProject.GetEvaluatedProjectItems().Where(item => string.Equals(item.ItemType, "Import", StringComparison.OrdinalIgnoreCase)).Select(item => item.EvaluatedInclude), implicitDefines),
                IntermediateAssemblyFileName = msbuildProject is null ? null : IntermediateAssembly(projectFileName, msbuildProject.GetEvaluatedProperty),
                OutputType = msbuildProject?.GetEvaluatedProperty("OutputType"),
                NoWarn = platformProperty("NoWarn"),
                WarningsAsErrors = msbuildProject?.GetEvaluatedProperty("WarningsAsErrors"),
                WarningsNotAsErrors = msbuildProject?.GetEvaluatedProperty("WarningsNotAsErrors"),
                TreatWarningsAsErrors = string.Equals(msbuildProject?.GetEvaluatedProperty("TreatWarningsAsErrors"), "true", StringComparison.OrdinalIgnoreCase),
                AllowUnsafeBlocks = string.Equals(msbuildProject?.GetEvaluatedProperty("AllowUnsafeBlocks"), "true", StringComparison.OrdinalIgnoreCase),
                CheckForOverflowUnderflow = string.Equals(msbuildProject?.GetEvaluatedProperty("CheckForOverflowUnderflow"), "true", StringComparison.OrdinalIgnoreCase),
                GlobalUsings = GlobalUsingDirectives(platformItems("Using").Select(item => (item.Include, item.Metadata("Alias"), item.Metadata("Static")))),
                GeneratedFileNames = msbuildProject is null || usesXamlSourceGenerator
                    ? Array.Empty<string>()
                    : AndroidResourceFile(projectFileName, msbuildProject.GetEvaluatedProperty).Concat(XamlGeneratedFileNames(project.Directory.ToString(), msbuildProject.GetEvaluatedProperty("IntermediateOutputPath"), language,
                        msbuildProject.GetEvaluatedProjectItems()
                            .Where(item => string.Equals(item.ItemType, "ApplicationDefinition", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(item.ItemType, "Page", StringComparison.OrdinalIgnoreCase))
                            .Select(item => item.EvaluatedInclude),
                        winUI)).ToArray(),
            };
        }

        /// <summary>
        /// A referenced project of the solution is analysed from its source. Reference resolution also lists its built
        /// assembly; with both, the compilation imports one assembly twice (CS1704), so the assembly is replaced by the
        /// project reference - for indirectly referenced projects too, so that every one is seen the same way.
        /// </summary>
        public static (string[] References, string[] ProjectReferences) ReferSourceProjects(string projectFileName,
            IReadOnlyList<string> references, IReadOnlyList<string> projectReferences,
            IReadOnlyList<(string ProjectFile, string AssemblyName, string? OutputAssembly)> solutionProjects)
        {
            var projects = projectReferences.ToList();
            var remaining = new List<string>();
            foreach (var reference in references)
            {
                var source = solutionProjects.FirstOrDefault(candidate =>
                    !string.Equals(candidate.ProjectFile, projectFileName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Path.GetFileNameWithoutExtension(reference), candidate.AssemblyName, StringComparison.OrdinalIgnoreCase)
                    // Its own output, not a package that happens to have the same name.
                    && (string.Equals(reference, candidate.OutputAssembly, StringComparison.OrdinalIgnoreCase)
                        || reference.StartsWith(Path.GetDirectoryName(candidate.ProjectFile) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)));
                if (source.ProjectFile is null)
                    remaining.Add(reference);
                else if (!projects.Contains(source.ProjectFile, StringComparer.OrdinalIgnoreCase))
                    projects.Add(source.ProjectFile);
            }
            return (remaining.ToArray(), projects.ToArray());
        }

        // Only the projects the language service analyses from source.
        static IReadOnlyList<(string, string, string?)> SolutionOutputs(IProject project)
            => project.ParentSolution is not { } solution ? Array.Empty<(string, string, string?)>()
                : solution.Projects.OfType<MSBuildBasedProject>()
                    .Where(candidate => Path.GetExtension(candidate.FileName.ToString()) is { } extension
                        && (extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase) || extension.Equals(".vbproj", StringComparison.OrdinalIgnoreCase)))
                    .Select(candidate => (candidate.FileName.ToString(), candidate.AssemblyName, candidate.OutputAssemblyFullPath?.ToString()))
                    .ToArray();

        /// <summary>
        /// Where WPF's markup compiler writes the code of each ApplicationDefinition/Page: the XAML file's path
        /// below the project folder, or only its name when it lies outside, under the intermediate output folder.
        /// The build adds these files to Compile inside a target, so the evaluated items never list them, and
        /// without them InitializeComponent and every named element are unknown. They need not exist yet.
        /// WinUI's XAML compiler is another one: it writes two files, and InitializeComponent and the named elements
        /// are in the .g.i one.
        /// </summary>
        public static string[] XamlGeneratedFileNames(string projectDirectory, string? intermediateOutputPath, string language, IEnumerable<string> xamlFiles, bool winUI = false)
        {
            if (string.IsNullOrWhiteSpace(intermediateOutputPath))
                return Array.Empty<string>();
            var output = ResolveFullPath(projectDirectory, NormalizeSeparators(intermediateOutputPath.Trim()));
            var suffix = language == "Visual Basic" ? ".vb" : ".cs";
            var extensions = winUI ? new[] { ".g" + suffix, ".g.i" + suffix } : new[] { ".g" + suffix };
            return xamlFiles
                .Where(include => !string.IsNullOrWhiteSpace(include))
                .Select(include => ResolveFullPath(projectDirectory, NormalizeSeparators(include)))
                .SelectMany(path => {
                    var relative = Path.GetRelativePath(projectDirectory, path);
                    if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal))
                        relative = Path.GetFileName(path);
                    return extensions.Select(extension => Path.Combine(output, Path.ChangeExtension(relative, null) + extension));
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            static string NormalizeSeparators(string path) => path.Replace('\\', Path.DirectorySeparatorChar);
        }

        /// <summary>
        /// The C# global using directives the SDK's GenerateGlobalUsings target would write for the
        /// evaluated <c>Using</c> items (ImplicitUsings and explicit ones). That target never runs for the
        /// language service, and without it an ImplicitUsings project does not compile in the host.
        /// </summary>
        public static string[] GlobalUsingDirectives(IEnumerable<(string Include, string? Alias, string? Static)> usings)
            => usings
                .Where(item => !string.IsNullOrWhiteSpace(item.Include))
                .Select(item => !string.IsNullOrWhiteSpace(item.Alias)
                    ? item.Alias!.Trim() + " = global::" + item.Include.Trim()
                    : string.Equals(item.Static?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
                        ? "static global::" + item.Include.Trim()
                        : "global::" + item.Include.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray();

        const string XamlSourceGeneratorProperty = "UseLibreWpfXamlSourceGenerator";

        static bool UsesXamlSourceGenerator(string? propertyValue) => IsTrue(propertyValue);

        // The Razor SDK adds its generator, the .razor/.cshtml files and the options they need (each file's target path,
        // the Razor language version) to the compiler inputs only inside the build. Without them every component is an
        // unknown type. The options come from the file the build writes for the compiler; RazorCompilerOptions has it written before.
        static bool UsesRazorSourceGenerator(Func<string, string?> property)
            => IsTrue(property("UseRazorSourceGenerator")) && !string.IsNullOrWhiteSpace(property("RazorSdkDirectoryRoot"));

        static bool IsRazorItem(string itemType, string include)
            => itemType is "Content" or "RazorComponent" or "RazorGenerate" && LanguageServiceProjectSnapshot.IsRazorFile(include);

        static IEnumerable<string> RazorGenerators(Func<string, string?>? property)
        {
            if (property is null || !UsesRazorSourceGenerator(property))
                return Array.Empty<string>();
            var directory = Path.Combine(property("RazorSdkDirectoryRoot")!.Trim().Replace('\\', Path.DirectorySeparatorChar), "source-generators");
            return Directory.Exists(directory) ? Directory.GetFiles(directory, "*.dll").Select(Path.GetFullPath).ToArray() : Array.Empty<string>();
        }

        static IEnumerable<string> RazorEditorConfig(string projectFileName, Func<string, string?> property)
            => UsesRazorSourceGenerator(property) && IntermediateFile(projectFileName, property,
                Path.GetFileNameWithoutExtension(projectFileName) + RazorCompilerOptions.FileNameEnd) is { } path
                ? new[] { path } : Array.Empty<string>();

        static string? IntermediateAssembly(string projectFileName, Func<string, string?> property)
            => property("TargetName") is { Length: > 0 } name ? IntermediateFile(projectFileName, property, name + (NullIfEmpty(property("TargetExt")) ?? ".dll")) : null;

        static string? IntermediateFile(string projectFileName, Func<string, string?> property, string fileName)
            => property("IntermediateOutputPath") is { } output && !string.IsNullOrWhiteSpace(output)
                ? ResolveFullPath(Path.GetDirectoryName(projectFileName)!, Path.Combine(output.Trim().Replace('\\', Path.DirectorySeparatorChar), fileName)) : null;

        // .NET for Android writes the project's Resource class, which refers to the resource assembly, before it compiles. The file
        // need not exist yet.
        static IEnumerable<string> AndroidResourceFile(string projectFileName, Func<string, string?> property)
            => string.Equals(property("TargetPlatformIdentifier")?.Trim(), "android", StringComparison.OrdinalIgnoreCase)
                && IntermediateFile(projectFileName, property, "__Microsoft.Android.Resource.Designer.cs") is { } path
                ? new[] { path } : Array.Empty<string>();

        /// <summary>The compiler features of the evaluated project, as the Csc task passes them.</summary>
        public static IReadOnlyDictionary<string, string> CompilerFeatures(Func<string, string?>? property)
        {
            var features = new Dictionary<string, string>(StringComparer.Ordinal);
            if (property is null)
                return features;
            foreach (var feature in (property("Features") ?? "").Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var equals = feature.IndexOf('=');
                features[equals > 0 ? feature.Substring(0, equals) : feature] = equals > 0 ? feature.Substring(equals + 1) : "true";
            }
            var interceptors = SplitProperty(property("InterceptorsNamespaces")).Concat(SplitProperty(property("InterceptorsPreviewNamespaces"))).Distinct().ToArray();
            if (interceptors.Length > 0)
                features["InterceptorsNamespaces"] = string.Join(";", interceptors);
            return features;
        }

        /// <summary>What the Vbc task passes for the evaluated project; see <see cref="LanguageServiceProjectSnapshot.VisualBasicOptions"/>.</summary>
        public static IReadOnlyDictionary<string, string> VisualBasicOptions(string language, Func<string, string?> property, IEnumerable<string> imports, IReadOnlyList<string>? implicitDefines = null)
        {
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            if (language != "Visual Basic")
                return options;
            foreach (var name in new[] { "RootNamespace", "OptionStrict", "OptionStrictType", "OptionExplicit", "OptionInfer", "OptionCompare", "FinalDefineConstants" })
                if (NullIfEmpty(property(name)) is { } value)
                    options[name] = value;
            if (implicitDefines is { Count: > 0 })
                options["FinalDefineConstants"] = string.Join(",", new[] { options.GetValueOrDefault("FinalDefineConstants") }
                    .Where(value => value != null).Concat(implicitDefines.Select(symbol => symbol + "=-1")));
            options["Import"] = string.Join("\n", imports.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
            return options;
        }

        static bool IsTrue(string? propertyValue)
            => string.Equals(propertyValue?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

        static LanguageServiceProjectSnapshot? TryEvaluateForTargetFramework(IProject project, string projectFileName, string language, string targetFramework)
        {
            var fingerprint = project is MSBuildBasedProject fingerprinted ? ReferenceResolutionCache.Fingerprint(fingerprinted) : null;
            // Which references are projects depends on the solution: a project added to it or removed from it changes the snapshot.
            if (fingerprint is not null && project.ParentSolution is { } solution)
                fingerprint += "|" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", Analysed(solution.Projects)
                    .Select(other => Path.GetRelativePath(solution.Directory.ToString(), other.FileName.ToString())).Order(StringComparer.Ordinal)))));
            var cached = TfmEvaluationCache.TryLoad(projectFileName, targetFramework, fingerprint);
            if (cached is not null)
                return cached;

            MSBuildInternals.InitializeMSBuildEnvironment();

            var collection = new Microsoft.Build.Evaluation.ProjectCollection();
            try
            {
                // In the active configuration: without it, the project's default (Debug) decides the symbols and the output.
                var properties = new Dictionary<string, string> { ["TargetFramework"] = targetFramework };
                if (!string.IsNullOrEmpty(project.ActiveConfiguration.Configuration))
                    properties["Configuration"] = project.ActiveConfiguration.Configuration;
                if (!string.IsNullOrEmpty(project.ActiveConfiguration.Platform))
                    properties["Platform"] = project.ActiveConfiguration.Platform;
                var evaluated = collection.LoadProject(
                    projectFileName,
                    properties,
                    toolsVersion: null);

                var projectDirectory = project.Directory.ToString();

                var documents = evaluated.GetItems("Compile")
                    .Select(item => ResolveFullPath(projectDirectory, item.EvaluatedInclude))
                    .Where(File.Exists)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                // Declared references plus the slice's resolved ones: the framework's and the packages' assemblies.
                // The same run records the slice's analyzers and source generators.
                var resolvedReferences = project is MSBuildBasedProject msbuildSlice && SD.GetService<IMSBuildEngine>() is ITargetFrameworkReferenceResolver resolver
                    ? resolver.ResolveReferences(msbuildSlice, targetFramework)
                    : Array.Empty<string>();
                var references = evaluated.GetItems("Reference")
                    .Select(item => GetReferenceHintPath(projectDirectory, item))
                    .Concat(resolvedReferences)
                    .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                var projectReferences = evaluated.GetItems("ProjectReference")
                    .Select(item => ResolveFullPath(projectDirectory, item.EvaluatedInclude))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                (references, projectReferences) = ReferSourceProjects(projectFileName, references, AnalysedReferences(project.ParentSolution, projectReferences), SolutionOutputs(project));

                // A slice whose resolution failed (an unrestored project, typically) is not cached.
                var sliceResolved = resolvedReferences.Count > 0;
                var analyzers = !WorkspaceTrust.IsAllowed(TrustCapability.LoadAnalyzers) ? Array.Empty<string>() : ResolvedAnalyzerPaths.Filter(evaluated.GetItems("Analyzer")
                        .Select(item => ResolveFullPath(projectDirectory, item.EvaluatedInclude))
                        .Concat(ResolvedAnalyzerPaths.TryGet(projectFileName, targetFramework) ?? Array.Empty<string>())
                        .Concat(RazorGenerators(evaluated.GetPropertyValue))
                        .Where(File.Exists))
                    .ToArray();

                // See FromProject: an XSG project's pages are AdditionalFiles only inside the build.
                var additionalFiles = evaluated.GetItems("AdditionalFiles")
                    .Concat(UsesXamlSourceGenerator(evaluated.GetPropertyValue(XamlSourceGeneratorProperty))
                        ? evaluated.GetItems("ApplicationDefinition").Concat(evaluated.GetItems("Page"))
                        : Enumerable.Empty<Microsoft.Build.Evaluation.ProjectItem>())
                    .Concat(UsesRazorSourceGenerator(evaluated.GetPropertyValue)
                        ? evaluated.Items.Where(item => IsRazorItem(item.ItemType, item.EvaluatedInclude))
                        : Enumerable.Empty<Microsoft.Build.Evaluation.ProjectItem>())
                    .Select(item => ResolveFullPath(projectDirectory, item.EvaluatedInclude))
                    .Where(File.Exists)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                Func<string, string?> platformProperty = evaluated.GetPropertyValue;
                Func<string, IEnumerable<(string Include, Func<string, string?> Metadata)>> platformItems =
                    type => evaluated.GetItems(type).Select(item => (item.EvaluatedInclude, (Func<string, string?>)item.GetMetadataValue));
                if (WorkloadEvaluation.TryGet(projectFileName, targetFramework) is { } workload)
                    (platformProperty, platformItems) = (workload.Over(platformProperty), workload.Over(platformItems));
                var globalUsings = GlobalUsingDirectives(platformItems("Using").Select(item => (item.Include, item.Metadata("Alias"), item.Metadata("Static"))));
                var implicitDefines = ImplicitDefineConstants.Get(platformProperty, platformItems);

                var snapshot = new LanguageServiceProjectSnapshot(
                    projectFileName,
                    language,
                    documents,
                    references,
                    projectReferences,
                    SplitProperty(platformProperty("DefineConstants")).Union(implicitDefines).ToArray(),
                    NullIfEmpty(evaluated.GetPropertyValue("LangVersion")),
                    NullIfEmpty(evaluated.GetPropertyValue("Nullable")),
                    targetFramework,
                    analyzers,
                    additionalFiles)
                {
                    AnalyzerConfigFileNames = evaluated.GetItems("GlobalAnalyzerConfigFiles").Concat(evaluated.GetItems("EditorConfigFiles"))
                        .Select(item => ResolveFullPath(projectDirectory, item.EvaluatedInclude)).Where(File.Exists)
                        .Concat(RazorEditorConfig(projectFileName, evaluated.GetPropertyValue)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    CompilerFeatures = CompilerFeatures(evaluated.GetPropertyValue),
                    VisualBasicOptions = VisualBasicOptions(language, evaluated.GetPropertyValue, evaluated.GetItems("Import").Select(item => item.EvaluatedInclude), implicitDefines),
                    IntermediateAssemblyFileName = IntermediateAssembly(projectFileName, evaluated.GetPropertyValue),
                    OutputType = evaluated.GetPropertyValue("OutputType"),
                    NoWarn = platformProperty("NoWarn"),
                    WarningsAsErrors = evaluated.GetPropertyValue("WarningsAsErrors"),
                    WarningsNotAsErrors = evaluated.GetPropertyValue("WarningsNotAsErrors"),
                    TreatWarningsAsErrors = string.Equals(evaluated.GetPropertyValue("TreatWarningsAsErrors"), "true", StringComparison.OrdinalIgnoreCase),
                    AllowUnsafeBlocks = string.Equals(evaluated.GetPropertyValue("AllowUnsafeBlocks"), "true", StringComparison.OrdinalIgnoreCase),
                    CheckForOverflowUnderflow = string.Equals(evaluated.GetPropertyValue("CheckForOverflowUnderflow"), "true", StringComparison.OrdinalIgnoreCase),
                    GlobalUsings = globalUsings,
                    GeneratedFileNames = UsesXamlSourceGenerator(evaluated.GetPropertyValue(XamlSourceGeneratorProperty))
                        ? Array.Empty<string>()
                        : AndroidResourceFile(projectFileName, evaluated.GetPropertyValue).Concat(XamlGeneratedFileNames(projectDirectory, evaluated.GetPropertyValue("IntermediateOutputPath"), language,
                            evaluated.GetItems("ApplicationDefinition").Concat(evaluated.GetItems("Page")).Select(item => item.EvaluatedInclude),
                            IsTrue(evaluated.GetPropertyValue("UseWinUI")))).ToArray(),
                };

                if (sliceResolved)
                    TfmEvaluationCache.Save(projectFileName, targetFramework, fingerprint, snapshot);
                return snapshot;
            }
            catch (Exception ex)
            {
                ICSharpCode.Core.LoggingService.Warn(
                    $"Per-TFM evaluation failed for '{projectFileName}' ({targetFramework}); falling back to the project-wide snapshot: {ex.Message}");
                return null;
            }
            finally
            {
                collection.UnloadAllProjects();
                collection.Dispose();
            }
        }

        static string ResolveFullPath(string projectDirectory, string include)
        {
            return Path.IsPathRooted(include) ? include : Path.GetFullPath(Path.Combine(projectDirectory, include));
        }

        /// <summary>
        /// Resolves the project's actual Compile items. For SDK-style projects, <see cref="IProject.GetItemsOfType"/>
        /// only ever sees literal <c>&lt;Compile Include="..."/&gt;</c> entries in the .csproj/.vbproj
        /// XML - for the common case of a project relying purely on the SDK's implicit glob (no
        /// explicit Compile items at all), that's an empty or incomplete list, silently hiding
        /// whole files from GoToDefinition/Find References/Rename (see doc/opendevelop.md,
        /// ProjectDisplayItems has the same "SDK-style projects don't list their implicitly-globbed
        /// Compile items in p.Items" note for Solution Explorer's own tree). SD.MSBuildBasedProject.GetEvaluatedProjectItems()
        /// runs a real MSBuild evaluation and sees the glob-expanded item list, same as Solution
        /// Explorer already does via ProjectDisplayItems.GetEvaluatedProjectDisplayItems.
        /// </summary>
        static IReadOnlyList<string> GetCompileDocumentPaths(IProject project, MSBuildBasedProject? msbuildProject)
        {
            if (msbuildProject != null && msbuildProject.IsSdkStyleProject)
            {
                var projectDirectory = project.Directory.ToString();
                return msbuildProject.GetEvaluatedProjectItems()
                    .Where(item => string.Equals(item.ItemType, "Compile", StringComparison.OrdinalIgnoreCase))
                    .Select(item => ResolveFullPath(projectDirectory, item.EvaluatedInclude))
                    .Where(File.Exists)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            return project.GetItemsOfType(ItemType.Compile)
                .Select(item => item.FileName?.ToString())
                .Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        static string? GetReferenceHintPath(string projectDirectory, Microsoft.Build.Evaluation.ProjectItem item)
        {
            var hintPath = item.GetMetadataValue("HintPath");
            if (!string.IsNullOrWhiteSpace(hintPath))
                return ResolveFullPath(projectDirectory, hintPath);

            return Path.IsPathRooted(item.EvaluatedInclude) ? item.EvaluatedInclude : null;
        }

        /// <summary>
        /// Assembly paths from MSBuild's own reference resolution, or nothing when it is
        /// unavailable. Never throws: an unrestored or unresolvable project must degrade to the
        /// declared references rather than break project loading for the whole solution.
        /// </summary>
        static IEnumerable<string?> ResolveReferencePaths(IProject project)
        {
            if (project is not MSBuildBasedProject msbuildProject)
                return Array.Empty<string?>();
            var fingerprint = ReferenceResolutionCache.Fingerprint(msbuildProject);
            if (fingerprint is not null && ReferenceResolutionCache.TryLoad(msbuildProject, fingerprint) is { } cached)
                return cached;
            if (batchedReferencePaths.Value is { } batch && batch.TryGetValue(msbuildProject, out var batched))
            {
                var paths = batched.Select(path => (string?)path).ToArray();
                if (fingerprint is not null)
                    ReferenceResolutionCache.Save(msbuildProject, fingerprint, paths);
                return paths;
            }
            try
            {
                var engine = SD.GetService<IMSBuildEngine>();
                if (engine == null)
                    return Array.Empty<string?>();
                var resolved = engine.ResolveAssemblyReferences(msbuildProject)
                    .Select(GetReferenceHintPath)
                    .ToArray();
                if (fingerprint is not null)
                    ReferenceResolutionCache.Save(msbuildProject, fingerprint, resolved);
                return resolved;
            }
            catch (Exception ex)
            {
                ICSharpCode.Core.LoggingService.Warn(
                    $"LanguageServiceProjectSnapshot: reference resolution failed for '{project.FileName}'. {ex.Message}");
                return Array.Empty<string?>();
            }
        }

        static string? GetReferenceHintPath(ProjectItem item)
        {
            var hintPath = item.GetEvaluatedMetadata("HintPath");
            if (!string.IsNullOrWhiteSpace(hintPath))
            {
                return Path.IsPathRooted(hintPath)
                    ? hintPath
                    : Path.GetFullPath(Path.Combine(item.Project.Directory.ToString(), hintPath));
            }

            var include = item.Include;
            return Path.IsPathRooted(include) ? include : null;
        }

        static IEnumerable<string> SplitProperty(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                yield break;

            foreach (var part in value.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = part.Trim();
                if (trimmed.Length > 0)
                    yield return trimmed;
            }
        }

        static string? NullIfEmpty(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        /// <summary>Reference-resolution cache hits and misses since the IDE started, for
        /// od.perf.timeline.</summary>
        public static string ReferenceCacheStatistics =>
            $"reference cache {ReferenceResolutionCache.Hits} hit(s), {ReferenceResolutionCache.Misses} miss(es)";

        /// <summary>
        /// Persists MSBuild's ResolveReferences result per project. Resolving it costs a child
        /// `dotnet msbuild` process (~0.7 s per project, the bulk of opening a solution: 62 s of 138 s
        /// for 87 projects, doc/technotes/fast-mode.md), and its answer can only change when an input
        /// of that evaluation does. So the key is those inputs: the SDK the child runs under, the
        /// project file, every import its evaluation read (Directory.Build.*, Directory.Packages.props,
        /// NuGet's generated nuget.g.props/targets, the SDK's own targets) and the restore output
        /// project.assets.json. Files inside the solution directory are keyed by content, so a touched
        /// but unchanged file is still a hit; files outside it (SDK installs, the NuGet package cache)
        /// are immutable once installed and are keyed by path, size and write time, so they are not
        /// read on every open. Nothing here is a timestamp of the cache entry itself.
        /// </summary>
        static class ReferenceResolutionCache
        {
            internal static int Hits, Misses;

            sealed class Entry
            {
                public string Fingerprint { get; set; } = "";
                public string?[] ReferencePaths { get; set; } = Array.Empty<string?>();
                // Null in an entry written before analyzers were recorded: resolve again rather than
                // serve references whose source generators would be missing.
                public string[]? AnalyzerPaths { get; set; }
                public WorkloadEvaluation? Workload { get; set; }
            }

            public static string? Fingerprint(MSBuildBasedProject project)
            {
                try
                {
                    var solutionDirectory = project.ParentSolution?.Directory.ToString();
                    var inputs = project.GetEvaluationInputFiles().ToList();
                    var assetsFile = project.GetEvaluatedProperty("ProjectAssetsFile");
                    if (!string.IsNullOrWhiteSpace(assetsFile))
                        inputs.Add(assetsFile);

                    // The SDK this project's references are resolved with: its own when it targets a
                    // framework the IDE's SDK cannot build (a pre-release SDK 11 for net11.0), so
                    // replacing or removing that SDK invalidates the entry. For every other project it
                    // is the effective SDK at its highest version - the same string as before.
                    var sdk = Project.Sdk.DotNetSdkService.ResolveSdkForProject(project);
                    var text = new StringBuilder();
                    // A null SDK (no supported .NET 10+ install) still has to yield a stable
                    // fingerprint, so an empty slot stands in rather than throwing here.
                    // The analyzer switch changes what an entry holds (OD_RESOLVE_ANALYZERS).
                    // v2 stores the complete resolved list, including SDK analyzers; older entries
                    // were filtered before being cached and cannot satisfy the new option.
                    text.Append(ResolvedAnalyzerPaths.Enabled ? "v2|" : "v2-noanalyzers|").Append(WorkspaceTrust.FingerprintToken()).Append('|').Append(sdk?.Sdk?.DotnetExecutablePath ?? string.Empty).Append('|').Append(sdk?.Version ?? string.Empty).Append(Project.Sdk.VisualStudioBuildTools.CacheKey).Append('\n');
                    // The IDE's evaluation does not read the workloads' files, so an installed or updated one shows only here.
                    // "workload1": entries from before the workload's evaluation was recorded have no platform usings.
                    if (WorkloadEvaluation.AppliesTo(project, null))
                        text.Append("workload1|").Append(InstalledPacks(sdk?.Sdk?.DotnetExecutablePath)).Append('\n');
                    // Project references resolve to the output folder of the configuration they build with.
                    text.Append(project.ActiveConfiguration).Append('|');
                    if (project.ParentSolution is { } solution)
                        text.Append(SolutionConfigurationContents.For(solution, solution.ActiveConfiguration));
                    text.Append('\n');
                    foreach (var input in inputs.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                    {
                        text.Append(input).Append('|');
                        var file = new FileInfo(input);
                        if (!file.Exists)
                            text.Append("absent");
                        else if (solutionDirectory is not null && IsUnder(input, solutionDirectory))
                            text.Append(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(input))));
                        else
                            text.Append(file.Length).Append('|').Append(file.LastWriteTimeUtc.Ticks);
                        text.Append('\n');
                    }
                    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
                }
                catch (Exception ex)
                {
                    ICSharpCode.Core.LoggingService.Warn(
                        $"LanguageServiceProjectSnapshot: cannot fingerprint '{project.FileName}', resolving references without the cache. {ex.Message}");
                    return null;
                }
            }

            static string InstalledPacks(string? dotnet)
            {
                var packs = dotnet is null ? null : Path.Combine(Path.GetDirectoryName(dotnet)!, "packs");
                return packs is null || !Directory.Exists(packs) ? string.Empty
                    : string.Join(";", Directory.GetDirectories(packs).SelectMany(Directory.GetDirectories)
                        .Select(path => Path.GetRelativePath(packs, path)).OrderBy(path => path, StringComparer.Ordinal));
            }

            /// <summary>Like <see cref="TryLoad"/>, without counting a hit or a miss.</summary>
            public static string?[]? Peek(MSBuildBasedProject project, string fingerprint)
            {
                var path = GetCacheFilePath(project);
                try
                {
                    if (path is null || !File.Exists(path))
                        return null;
                    var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path));
                    return entry is not null && entry.Fingerprint == fingerprint && entry.AnalyzerPaths is not null ? entry.ReferencePaths : null;
                }
                catch
                {
                    return null;
                }
            }

            public static string?[]? TryLoad(MSBuildBasedProject project, string fingerprint)
            {
                var path = GetCacheFilePath(project);
                try
                {
                    if (path is not null && File.Exists(path))
                    {
                        var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path));
                        if (entry is not null && entry.Fingerprint == fingerprint && entry.AnalyzerPaths is not null)
                        {
                            System.Threading.Interlocked.Increment(ref Hits);
                            ResolvedAnalyzerPaths.Record(project.FileName.ToString(), entry.AnalyzerPaths);
                            WorkloadEvaluation.Record(project.FileName.ToString(), null, entry.Workload);
                            return entry.ReferencePaths;
                        }
                    }
                }
                catch (Exception ex)
                {
                    ICSharpCode.Core.LoggingService.Warn(
                        $"LanguageServiceProjectSnapshot: unreadable reference cache for '{project.FileName}', resolving again. {ex.Message}");
                }
                System.Threading.Interlocked.Increment(ref Misses);
                return null;
            }

            public static void Save(MSBuildBasedProject project, string fingerprint, string?[] referencePaths)
            {
                // An empty resolution is what an unrestored (or mid-restore) project produces. Caching
                // it would pin "no references" until an input changed; resolve again next time instead.
                // (Same rule, and the same measured failure, as TfmEvaluationCache.TryLoad.)
                if (!referencePaths.Any(path => !string.IsNullOrWhiteSpace(path)))
                    return;
                var path = GetCacheFilePath(project);
                if (path is null)
                    return;
                try
                {
                    SolutionCacheFolder.CreateFor(path);
                    var temporary = path + ".tmp";
                    // Only a resolution that recorded its analyzers is complete enough to serve later.
                    if (ResolvedAnalyzerPaths.TryGet(project.FileName.ToString()) is not { } analyzers)
                        return;
                    File.WriteAllText(temporary, JsonSerializer.Serialize(new Entry
                    {
                        Fingerprint = fingerprint,
                        ReferencePaths = referencePaths,
                        AnalyzerPaths = analyzers.ToArray(),
                        Workload = WorkloadEvaluation.TryGet(project.FileName.ToString(), null),
                    }));
                    File.Move(temporary, path, overwrite: true);
                }
                catch (Exception ex)
                {
                    ICSharpCode.Core.LoggingService.Warn(
                        $"LanguageServiceProjectSnapshot: failed to write the reference cache for '{project.FileName}'. {ex.Message}");
                }
            }

            static string? GetCacheFilePath(MSBuildBasedProject project)
            {
                var solutionDirectory = project.ParentSolution?.Directory.ToString();
                if (solutionDirectory is null)
                    return null;
                // Named by the project's path relative to the solution, so the entry survives the
                // solution folder being moved or checked out elsewhere (the fingerprint decides
                // whether it still applies there).
                var relative = Path.GetRelativePath(solutionDirectory, project.FileName.ToString()).Replace('\\', '/');
                var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative.ToUpperInvariant())));
                return Path.Combine(solutionDirectory, ".od", "roslyn-reference-cache", name + ".json");
            }

            static bool IsUnder(string path, string directory)
            {
                var relative = Path.GetRelativePath(directory, path);
                return !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
            }
        }

        /// <summary>
        /// Persists the result of <see cref="TryEvaluateForTargetFramework"/> - a real MSBuild
        /// design-time evaluation via a throwaway <see cref="Microsoft.Build.Evaluation.ProjectCollection"/>
        /// - across process restarts, in a `.od` folder next to the open solution (mirroring what
        /// Visual Studio's `.vs`/ComponentModelCache does for its own design-time build results).
        /// Invalidated by either: an edit to the .csproj/.vbproj itself (PackageReference bump, a
        /// new TargetFrameworks entry, ...), or any file under the project directory being newer
        /// than the cache entry - the latter is what actually matters for a project whose Compile
        /// items come entirely from the SDK's implicit glob (the common case): adding/removing a
        /// .cs file never touches the project file at all, so without this check a stale entry
        /// would silently hide (or dangle a reference to) a file forever, breaking Find
        /// References/Rename for it. Deliberately does not follow imported .props/.targets outside
        /// the project directory (e.g. a shared Directory.Build.props one level up); an edit there
        /// won't be picked up until the project file itself changes or the cache is cleared.
        /// </summary>
        static class TfmEvaluationCache
        {
            sealed class Entry
            {
                public long ProjectFileWriteTimeUtcTicks { get; set; }
                // What the references were resolved from (restore output, imports, SDK, configuration). Null in an entry
                // written before they were: it lacks the framework's and the packages' assemblies.
                public string? Fingerprint { get; set; }
                public string[] Documents { get; set; } = Array.Empty<string>();
                public string[] References { get; set; } = Array.Empty<string>();
                public string[] ProjectReferences { get; set; } = Array.Empty<string>();
                public string[] PreprocessorSymbols { get; set; } = Array.Empty<string>();
                public string? LanguageVersion { get; set; }
                public string? NullableContext { get; set; }
                public string[] AnalyzerAssemblyFileNames { get; set; } = Array.Empty<string>();
                // Null in an entry written before AdditionalFiles were recorded: re-evaluate it
                // rather than serve a snapshot whose source generators silently see no inputs.
                public string[]? AdditionalFileNames { get; set; }
                public string[]? GlobalUsings { get; set; }
                public string[]? AnalyzerConfigFileNames { get; set; }
                // Null in an entry written before they, and the Razor inputs, were recorded.
                public Dictionary<string, string>? CompilerFeatures { get; set; }
                public string? IntermediateAssemblyFileName { get; set; }
                // Null in an entry written before they were recorded: a Visual Basic project would lack its imported namespaces.
                public Dictionary<string, string>? VisualBasicOptions { get; set; }
                // Null in an entry written before they were recorded: InitializeComponent would stay unknown.
                public string[]? GeneratedFileNames { get; set; }
                // Null in an entry written before OutputType was recorded: re-evaluate it, or an executable
                // would be analysed as a library (CS8805 on top-level statements).
                public string? OutputType { get; set; }
                public string? NoWarn { get; set; }
                public string? WarningsAsErrors { get; set; }
                public string? WarningsNotAsErrors { get; set; }
                public bool TreatWarningsAsErrors { get; set; }
                // Null in an entry written before it was recorded: unsafe code would stay an error (CS0227).
                public bool? AllowUnsafeBlocks { get; set; }
                public bool CheckForOverflowUnderflow { get; set; }
                // Whether the entry's analyzers include resolved ones (OD_RESOLVE_ANALYZERS).
                public bool AnalyzersResolved { get; set; }
                // False in an entry written before the symbols included the SDK's NET8_0_OR_GREATER and the like.
                public bool ImplicitDefines { get; set; }
                public bool? IncludeSdkCodeQualityAnalyzers { get; set; }
            }

            public static LanguageServiceProjectSnapshot? TryLoad(string projectFileName, string targetFramework, string? fingerprint)
            {
                var path = GetCacheFilePath(projectFileName, targetFramework);
                if (path is null || fingerprint is null || !File.Exists(path))
                    return null;

                try
                {
                    var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path));
                    if (entry is null || entry.Fingerprint != fingerprint || entry.AdditionalFileNames is null || entry.GlobalUsings is null || entry.AnalyzerConfigFileNames is null || entry.GeneratedFileNames is null || entry.CompilerFeatures is null || entry.VisualBasicOptions is null || entry.OutputType is null || entry.AllowUnsafeBlocks is null || !entry.ImplicitDefines
                        || entry.AnalyzersResolved != ResolvedAnalyzerPaths.Enabled
                        || entry.IncludeSdkCodeQualityAnalyzers != ResolvedAnalyzerPaths.IncludeSdkCodeQualityAnalyzers)
                        return null;
                    if (File.GetLastWriteTimeUtc(projectFileName).Ticks != entry.ProjectFileWriteTimeUtcTicks)
                        return null;
                    if (ProjectTreeChangedSince(Path.GetDirectoryName(projectFileName)!, File.GetLastWriteTimeUtc(path)))
                        return null;
                    // An entry with no metadata references at all is never a legitimate evaluation
                    // result - every C#/VB project resolves at least the framework reference set -
                    // so it can only have been written from an evaluation that ran before MSBuild
                    // could resolve anything (a project opened while a restore/build was still in
                    // flight, typically). Serving it is worse than re-evaluating: the Roslyn project
                    // it produces compiles nothing, so every symbol query over it answers "found
                    // nothing" instead of failing, and the cache key (project-file and project-tree
                    // write times) does not change afterwards, so the empty answer sticks for as
                    // long as the file sits on disk. Measured: OpenLens rendered "0 references" for
                    // symbols with obvious callers because SampleTestProject's cached entry held
                    // References: [] and 5 documents.
                    if (entry.References.Length == 0)
                    {
                        ICSharpCode.Core.LoggingService.Warn(
                            $"LanguageServiceProjectSnapshot: discarding .od TFM cache for '{projectFileName}' ({targetFramework}) - it holds no metadata references, which cannot be a real evaluation. Re-evaluating.");
                        return null;
                    }

                    // A document that no longer exists means the entry was written from an
                    // evaluation that still listed it (a file created and deleted around the write;
                    // the directory-time check above cannot tell). Roslyn then fails reading it and
                    // the whole project loses outline/folding (VSEditor tests' scratch files did).
                    if (entry.Documents.Any(document => !File.Exists(document)))
                        return null;

                    var language = string.Equals(Path.GetExtension(projectFileName), ".vbproj", StringComparison.OrdinalIgnoreCase)
                        ? "Visual Basic"
                        : "C#";
                    return new LanguageServiceProjectSnapshot(
                        projectFileName,
                        language,
                        entry.Documents,
                        entry.References,
                        entry.ProjectReferences,
                        entry.PreprocessorSymbols,
                        entry.LanguageVersion,
                        entry.NullableContext,
                        targetFramework,
                        entry.AnalyzerAssemblyFileNames,
                        entry.AdditionalFileNames)
                    {
                        GlobalUsings = entry.GlobalUsings,
                        AnalyzerConfigFileNames = entry.AnalyzerConfigFileNames,
                        GeneratedFileNames = entry.GeneratedFileNames,
                        CompilerFeatures = entry.CompilerFeatures,
                        VisualBasicOptions = entry.VisualBasicOptions,
                        IntermediateAssemblyFileName = entry.IntermediateAssemblyFileName,
                        OutputType = entry.OutputType,
                        NoWarn = entry.NoWarn, WarningsAsErrors = entry.WarningsAsErrors,
                        WarningsNotAsErrors = entry.WarningsNotAsErrors, TreatWarningsAsErrors = entry.TreatWarningsAsErrors,
                        AllowUnsafeBlocks = entry.AllowUnsafeBlocks == true, CheckForOverflowUnderflow = entry.CheckForOverflowUnderflow,
                    };
                }
                catch (Exception ex)
                {
                    ICSharpCode.Core.LoggingService.Warn(
                        $"LanguageServiceProjectSnapshot: failed to load .od TFM cache for '{projectFileName}' ({targetFramework}), re-evaluating. {ex.Message}");
                    return null;
                }
            }

            public static void Save(string projectFileName, string targetFramework, string? fingerprint, LanguageServiceProjectSnapshot snapshot)
            {
                var path = GetCacheFilePath(projectFileName, targetFramework);
                if (path is null || fingerprint is null)
                    return;

                try
                {
                    var entry = new Entry
                    {
                        Fingerprint = fingerprint,
                        ProjectFileWriteTimeUtcTicks = File.GetLastWriteTimeUtc(projectFileName).Ticks,
                        Documents = snapshot.DocumentFileNames.ToArray(),
                        References = snapshot.MetadataReferenceFileNames.ToArray(),
                        ProjectReferences = snapshot.ProjectReferenceFileNames.ToArray(),
                        PreprocessorSymbols = snapshot.PreprocessorSymbols.ToArray(),
                        LanguageVersion = snapshot.LanguageVersion,
                        NullableContext = snapshot.NullableContext,
                        AnalyzerAssemblyFileNames = snapshot.AnalyzerAssemblyFileNames.ToArray(),
                        AdditionalFileNames = snapshot.AdditionalFileNames.ToArray(),
                        GlobalUsings = snapshot.GlobalUsings.ToArray(),
                        AnalyzerConfigFileNames = snapshot.AnalyzerConfigFileNames.ToArray(),
                        GeneratedFileNames = snapshot.GeneratedFileNames.ToArray(),
                        CompilerFeatures = new Dictionary<string, string>(snapshot.CompilerFeatures),
                        VisualBasicOptions = new Dictionary<string, string>(snapshot.VisualBasicOptions),
                        IntermediateAssemblyFileName = snapshot.IntermediateAssemblyFileName,
                        OutputType = snapshot.OutputType ?? "",
                        NoWarn = snapshot.NoWarn, WarningsAsErrors = snapshot.WarningsAsErrors,
                        WarningsNotAsErrors = snapshot.WarningsNotAsErrors, TreatWarningsAsErrors = snapshot.TreatWarningsAsErrors,
                        AllowUnsafeBlocks = snapshot.AllowUnsafeBlocks, CheckForOverflowUnderflow = snapshot.CheckForOverflowUnderflow,
                        AnalyzersResolved = ResolvedAnalyzerPaths.Enabled,
                        ImplicitDefines = true,
                        IncludeSdkCodeQualityAnalyzers = ResolvedAnalyzerPaths.IncludeSdkCodeQualityAnalyzers,
                    };
                    SolutionCacheFolder.CreateFor(path);
                    File.WriteAllText(path, JsonSerializer.Serialize(entry));
                }
                catch (Exception ex)
                {
                    ICSharpCode.Core.LoggingService.Warn(
                        $"LanguageServiceProjectSnapshot: failed to write .od TFM cache for '{projectFileName}' ({targetFramework}). {ex.Message}");
                }
            }

            static string? GetCacheFilePath(string projectFileName, string targetFramework)
            {
                var solutionFileName = SD.ProjectService.CurrentSolution?.FileName;
                if (solutionFileName is null)
                    return null;

                var cacheDirectory = Path.Combine(solutionFileName.GetParentDirectory().ToString(), ".od", "roslyn-tfm-cache");
                var key = $"{projectFileName}|{targetFramework}";
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
                return Path.Combine(cacheDirectory, hash + ".json");
            }

            /// <summary>
            /// True if any file under <paramref name="projectDirectory"/> (excluding build output/
            /// cache directories, which churn on every build and never affect Compile-item
            /// evaluation) has a later write time than <paramref name="cacheWriteTimeUtc"/> - i.e. a
            /// file was added, removed, or edited since the cache entry was written. A plain
            /// filesystem stat walk, not a full evaluation, so it stays far cheaper than the
            /// MSBuild+Roslyn work it's guarding even though it isn't itself cached.
            /// </summary>
            static bool ProjectTreeChangedSince(string projectDirectory, DateTime cacheWriteTimeUtc)
            {
                try
                {
                    foreach (var directory in EnumerateRelevantDirectories(projectDirectory))
                    {
                        if (Directory.GetLastWriteTimeUtc(directory) > cacheWriteTimeUtc)
                            return true;
                        foreach (var file in Directory.EnumerateFiles(directory))
                        {
                            if (File.GetLastWriteTimeUtc(file) > cacheWriteTimeUtc)
                                return true;
                        }
                    }
                    return false;
                }
                catch (Exception ex)
                {
                    ICSharpCode.Core.LoggingService.Warn(
                        $"LanguageServiceProjectSnapshot: failed to check project tree freshness under '{projectDirectory}', re-evaluating. {ex.Message}");
                    return true;
                }
            }

            static readonly string[] ExcludedDirectoryNames = { "bin", "obj", ".od", ".git", ".vs" };

            /// <summary>
            /// Manually recurses (rather than SearchOption.AllDirectories) so an excluded directory
            /// - most importantly "obj", which NuGet/MSBuild can fill with thousands of restore/
            /// intermediate files - is never descended into at all, not just filtered out afterward.
            /// </summary>
            static IEnumerable<string> EnumerateRelevantDirectories(string root)
            {
                yield return root;
                var pending = new Stack<string>();
                pending.Push(root);
                while (pending.Count > 0)
                {
                    var current = pending.Pop();
                    foreach (var directory in Directory.EnumerateDirectories(current))
                    {
                        if (ExcludedDirectoryNames.Contains(Path.GetFileName(directory), StringComparer.OrdinalIgnoreCase))
                            continue;
                        yield return directory;
                        pending.Push(directory);
                    }
                }
            }
        }
    }
}
