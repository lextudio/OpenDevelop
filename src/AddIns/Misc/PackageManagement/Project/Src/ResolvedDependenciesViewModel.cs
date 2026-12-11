// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.NuGet;
using ICSharpCode.SharpDevelop.NuGet;
using ICSharpCode.SharpDevelop.Project;
using NuGet.Versioning;
using NuGet.Frameworks;

namespace ICSharpCode.PackageManagement
{
	/// <summary>Read-only resolved package graph for the open SDK-style projects.</summary>
	public sealed class ResolvedDependenciesViewModel : ViewModelBase<ResolvedDependenciesViewModel>, IDisposable
	{
		readonly IPackageManagementSolution solution;
		int readGeneration;
		int disposed;
		CancellationTokenSource scanCancellation = new CancellationTokenSource();

		public ResolvedDependenciesViewModel(IPackageManagementSolution solution)
		{
			this.solution = solution ?? throw new ArgumentNullException(nameof(solution));
			Dependencies = new ObservableCollection<ResolvedDependencyRow>();
			Consolidations = new ObservableCollection<PackageConsolidationRow>();
			HealthSummaries = new ObservableCollection<PackageHealthSummaryRow>();
			CentralVersions = new ObservableCollection<CentralPackageVersionRow>();
			SourceMappings = new ObservableCollection<SourceMappingRow>();
			VisibleHealthSummaries = new ObservableCollection<PackageHealthSummaryRow>();
			HealthFilters = new[] { "All findings", "Critical", "High or above", "Deprecated" };
			RefreshCommand = new DelegateCommand(_ => ReadDependencies());
			OpenMappingConfigurationCommand = new DelegateCommand(_ => OpenMappingConfiguration());
			OpenCentralPackagesFileCommand = new DelegateCommand(_ => OpenCentralPackagesFile());
			ApplyConsolidationCommand = new DelegateCommand(_ => ApplySelectedConsolidation(), _ => SelectedConsolidation != null && !PackageOperationGate.IsBusy);
		}

		public ObservableCollection<ResolvedDependencyRow> Dependencies { get; }
		public ObservableCollection<PackageConsolidationRow> Consolidations { get; }
		PackageConsolidationRow selectedConsolidation;
		public PackageConsolidationRow SelectedConsolidation {
			get { return selectedConsolidation; }
			set {
				selectedConsolidation = value;
				OnPropertyChanged(model => model.SelectedConsolidation);
				CommandManager.InvalidateRequerySuggested();
			}
		}
		/// <summary>One row per vulnerable/deprecated resolved identity, suitable for a solution-level audit.</summary>
		public ObservableCollection<PackageHealthSummaryRow> HealthSummaries { get; }
		/// <summary>Every declared CPM pin, including conditional entries that may not apply to the active TFM.</summary>
		public ObservableCollection<CentralPackageVersionRow> CentralVersions { get; }
		/// <summary>Every effective source-to-pattern rule from NuGet.Configuration.</summary>
		public ObservableCollection<SourceMappingRow> SourceMappings { get; }
		public ObservableCollection<PackageHealthSummaryRow> VisibleHealthSummaries { get; }
		public IReadOnlyList<string> HealthFilters { get; }
		/// <summary>Reloads the restored graph after a restore or project-file change.</summary>
		public ICommand RefreshCommand { get; }
		/// <summary>Opens the effective NuGet configuration files so source mappings can be edited in their owning scope.</summary>
		public ICommand OpenMappingConfigurationCommand { get; }
		/// <summary>Opens the props file that owns the selected central version, including conditional pins.</summary>
		public ICommand OpenCentralPackagesFileCommand { get; }
		public ICommand ApplyConsolidationCommand { get; }
		CentralPackageVersionRow selectedCentralVersion;
		public CentralPackageVersionRow SelectedCentralVersion {
			get { return selectedCentralVersion; }
			set { selectedCentralVersion = value; OnPropertyChanged(model => model.SelectedCentralVersion); }
		}
		string mappingConfigurationFiles;
		public string MappingConfigurationFiles {
			get { return mappingConfigurationFiles; }
			private set { mappingConfigurationFiles = value; OnPropertyChanged(model => model.MappingConfigurationFiles); }
		}
		string healthFilter = "All findings";
		public string HealthFilter {
			get { return healthFilter; }
			set { healthFilter = value ?? "All findings"; RefreshHealthSummaries(); OnPropertyChanged(model => model.HealthFilter); }
		}
		string message;
		public string Message {
			get { return message; }
			private set { message = value; OnPropertyChanged(model => model.Message); }
		}

		public void ReadDependencies()
		{
			if (Volatile.Read(ref disposed) != 0) return;
			int generation = Interlocked.Increment(ref readGeneration);
			scanCancellation.Cancel();
			scanCancellation = new CancellationTokenSource();
			CancellationToken cancellationToken = scanCancellation.Token;
			Dependencies.Clear();
			Consolidations.Clear();
			SelectedConsolidation = null;
			HealthSummaries.Clear();
			CentralVersions.Clear();
			SourceMappings.Clear();
			SelectedCentralVersion = null;
			VisibleHealthSummaries.Clear();
			Message = null;
			var mapping = PackageFeeds.CurrentMapping();
			var sources = PackageFeeds.Current();
			MappingConfigurationFiles = mapping.ConfigFiles;
			var mappingEntries = PackageFeeds.CurrentMappingEntries();
			foreach (var entry in mappingEntries) SourceMappings.Add(new SourceMappingRow(entry.Source, entry.Pattern));
			var centralEntries = new Dictionary<string, (string PropsFile, CentralPackageVersionsFile.Entry Entry, HashSet<string> Projects)>();
			foreach (MSBuildBasedProject project in solution.GetMSBuildProjects().OfType<MSBuildBasedProject>()) {
				ReadCentralVersions(project, centralEntries);
				string assetsFile = project.GetEvaluatedProperty("ProjectAssetsFile");
				if (string.IsNullOrEmpty(assetsFile) || !File.Exists(assetsFile))
					continue; // The project has not been restored yet.
				try {
					var versionOrigins = DirectVersionOrigins(project);
					foreach (NuGetResolvedDependencyTarget target in NuGetResolvedDependencyGraph.Read(assetsFile).Targets) {
						foreach (NuGetResolvedDependencyPackage package in target.Packages) {
							versionOrigins.TryGetValue(package.Id, out string versionOrigin);
							Dependencies.Add(new ResolvedDependencyRow(project.Name, project.FileName.ToString(), target.Name, package, versionOrigin, sources, mapping.Mapping, mappingEntries, mapping.ConfigFiles));
						}
					}
				} catch (Exception ex) {
					// Assets files are replaced during restore. A malformed or half-replaced file must not
					// make opening the package dialog fail; the next dialog/open after restore will retry.
					Message = "Could not read restored dependencies for '" + project.Name + "': " + ex.Message;
				}
			}
			foreach (var entry in centralEntries.Values.OrderBy(value => value.Entry.Id, StringComparer.OrdinalIgnoreCase)
				.ThenBy(value => value.Entry.Condition, StringComparer.Ordinal)) {
				CentralVersions.Add(new CentralPackageVersionRow(entry.PropsFile, entry.Entry, entry.Projects));
			}
			foreach (var group in Dependencies.Where(row => row.Kind == "Direct").GroupBy(row => row.Id, StringComparer.OrdinalIgnoreCase)) {
				var versions = group.Select(row => row.Version).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
				if (versions.Length > 1) Consolidations.Add(new PackageConsolidationRow(group.Key, group.ToArray()));
			}
			_ = ReadHealthAsync(generation, cancellationToken);
			_ = ValidateConsolidationCandidatesAsync(generation, cancellationToken);
		}

		void OpenMappingConfiguration()
		{
			IReadOnlyList<string> paths = PackageFeeds.MappingConfigurationPaths();
			if (paths.Count == 0) {
				Message = "NuGet did not report any configuration files for source mapping.";
				return;
			}
			SD.MainThread.InvokeIfRequired(() => {
				foreach (string path in paths.Where(File.Exists)) SD.FileService.OpenFile(ICSharpCode.Core.FileName.Create(path));
			});
		}

		void OpenCentralPackagesFile()
		{
			if (SelectedCentralVersion == null) {
				Message = "Select a central package version first.";
				return;
			}
			if (!File.Exists(SelectedCentralVersion.PropsFile)) {
				Message = "The selected Directory.Packages.props file no longer exists.";
				return;
			}
			SD.MainThread.InvokeIfRequired(() => SD.FileService.OpenFile(ICSharpCode.Core.FileName.Create(SelectedCentralVersion.PropsFile)));
		}

		void ApplySelectedConsolidation()
		{
			PackageConsolidationRow consolidation = SelectedConsolidation;
			if (consolidation == null) return;
			if (!consolidation.CandidateStatus.StartsWith("Compatible with listed targets", StringComparison.Ordinal)) {
				Message = "The selected candidate has not passed compatibility validation.";
				return;
			}
			if (!SD.MessageService.AskQuestion("Update " + consolidation.Id + " to " + consolidation.CandidateVersion + " in " + consolidation.Projects + "? All affected project files will be rolled back if an update or restore fails.")) return;
			int succeeded = 0;
			_ = PackageOperationGate.Run(
				() => { PackageConsolidationService.Apply(solution, consolidation); Interlocked.Exchange(ref succeeded, 1); },
				ex => Message = "Consolidation failed and was rolled back: " + ex.Message,
				() => { if (Interlocked.CompareExchange(ref succeeded, 0, 0) != 0) ReadDependencies(); });
		}

		static void ReadCentralVersions(MSBuildBasedProject project, Dictionary<string, (string PropsFile, CentralPackageVersionsFile.Entry Entry, HashSet<string> Projects)> entries)
		{
			if (!project.IsSdkStyleProject) return;
			if (!string.Equals(project.GetEvaluatedProperty("ManagePackageVersionsCentrally"), "true", StringComparison.OrdinalIgnoreCase)) return;
			string path = project.GetEvaluatedProperty("DirectoryPackagesPropsPath");
			if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
			try {
				foreach (CentralPackageVersionsFile.Entry entry in CentralPackageVersionsFile.ReadEntries(path)) {
					string key = path + "\n" + entry.Id + "\n" + entry.Version + "\n" + entry.Condition;
					if (!entries.TryGetValue(key, out var grouped)) {
						grouped = (path, entry, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
						entries.Add(key, grouped);
					}
					grouped.Projects.Add(project.Name);
				}
			} catch (Exception) {
				// Dependency loading will report an assets-file error separately. A malformed props file
				// must not prevent opening the package dialog.
			}
		}

		void RefreshHealthSummaries()
		{
			VisibleHealthSummaries.Clear();
			foreach (PackageHealthSummaryRow row in HealthSummaries.Where(MatchesHealthFilter)
				.OrderByDescending(row => NuGetPackageHealth.SeverityRank(row.Severity))
				.ThenBy(row => row.Id, StringComparer.OrdinalIgnoreCase)) {
				VisibleHealthSummaries.Add(row);
			}
		}

		bool MatchesHealthFilter(PackageHealthSummaryRow row) => HealthFilter switch {
			"Critical" => string.Equals(row.Severity, "Critical", StringComparison.OrdinalIgnoreCase),
			"High or above" => NuGetPackageHealth.SeverityRank(row.Severity) >= NuGetPackageHealth.SeverityRank("High"),
			"Deprecated" => !string.IsNullOrEmpty(row.Deprecated),
			_ => true
		};

		static IReadOnlyDictionary<string, string> DirectVersionOrigins(MSBuildBasedProject project)
		{
			var items = project.GetEvaluatedProjectItems();
			var centralIds = new HashSet<string>(items
				.Where(item => string.Equals(item.ItemType, "PackageVersion", StringComparison.OrdinalIgnoreCase))
				.Select(item => item.EvaluatedInclude)
				.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
			var origins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var item in items.Where(item => string.Equals(item.ItemType, "PackageReference", StringComparison.OrdinalIgnoreCase))) {
				if (string.IsNullOrWhiteSpace(item.EvaluatedInclude)) continue;
				string overrideVersion = SolutionPackages.MetadataValue(item.Metadata, "VersionOverride");
				string localVersion = SolutionPackages.MetadataValue(item.Metadata, "Version");
				origins[item.EvaluatedInclude] = !string.IsNullOrWhiteSpace(overrideVersion) ? "VersionOverride"
					: centralIds.Contains(item.EvaluatedInclude) ? "Central PackageVersion"
					: !string.IsNullOrWhiteSpace(localVersion) ? "Project Version"
					: "Version not declared";
			}
			return origins;
		}

		async Task ValidateConsolidationCandidatesAsync(int generation, CancellationToken cancellationToken)
		{
			try {
				var sources = PackageFeeds.Current();
				var mapping = PackageFeeds.CurrentMapping().Mapping;
				var validator = new NuGetPackageUpdateService();
				var consolidations = Consolidations.ToArray();
				var dependencies = Dependencies.ToArray();
				foreach (PackageConsolidationRow consolidation in consolidations) {
					if (!NuGetVersion.TryParse(consolidation.CandidateVersion, out NuGetVersion candidate)) {
						SD.MainThread.InvokeAsyncAndForget(() => { if (IsCurrent(generation)) consolidation.CandidateStatus = "Candidate is not a fixed NuGet version"; });
						continue;
					}
					var frameworks = dependencies.Where(row => row.Kind == "Direct" && string.Equals(row.Id, consolidation.Id, StringComparison.OrdinalIgnoreCase))
						.Select(row => ParseTargetFramework(row.Target)).Where(framework => framework != null).Distinct().ToArray();
					if (frameworks.Length == 0) {
						SD.MainThread.InvokeAsyncAndForget(() => { if (IsCurrent(generation)) consolidation.CandidateStatus = "No target framework data; candidate is unverified"; });
						continue;
					}
					var eligibleSources = PackageFeeds.ApplyMapping(sources, mapping, consolidation.Id);
					if (eligibleSources.Count == 0) {
						string mappingStatus = PackageFeeds.MappingStatus(sources, mapping, consolidation.Id);
						SD.MainThread.InvokeAsyncAndForget(() => { if (IsCurrent(generation)) consolidation.CandidateStatus = mappingStatus; });
						continue;
					}
					var result = await validator.ValidateVersionAsync(eligibleSources, consolidation.Id, candidate, frameworks, cancellationToken).ConfigureAwait(false);
					string status = result.SupportsTargetFrameworks
						? "Compatible with listed targets" + (string.IsNullOrEmpty(result.SourceName) ? string.Empty : " (" + result.SourceName + ")")
						: result.Found ? "Not compatible with every listed target"
						: !string.IsNullOrEmpty(result.FailureMessage) ? result.FailureMessage : "Not found in selected sources";
					SD.MainThread.InvokeAsyncAndForget(() => { if (IsCurrent(generation)) consolidation.CandidateStatus = status; });
				}
			} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
				// A refresh or dialog close superseded this scan.
			} catch (Exception ex) {
				SD.MainThread.InvokeAsyncAndForget(() => { if (IsCurrent(generation)) Message = "Could not validate consolidation candidates: " + ex.Message; });
			}
		}

		static NuGetFramework ParseTargetFramework(string target)
		{
			if (string.IsNullOrWhiteSpace(target)) return null;
			string framework = target.Split('/')[0];
			var parsed = NuGetFramework.ParseFolder(framework);
			return parsed.IsUnsupported ? null : parsed;
		}

		async Task ReadHealthAsync(int generation, CancellationToken cancellationToken)
		{
			try {
				var rows = Dependencies.GroupBy(row => row.Id + "\n" + row.Version, StringComparer.OrdinalIgnoreCase).ToArray();
				if (rows.Length == 0) return;
				var sources = PackageFeeds.Current();
				var mapping = PackageFeeds.CurrentMapping().Mapping;
				foreach (var group in rows) {
					cancellationToken.ThrowIfCancellationRequested();
					ResolvedDependencyRow sample = group.First();
					ResolvedDependencyRow[] affectedRows = group.ToArray();
					var eligibleSources = PackageFeeds.ApplyMapping(sources, mapping, sample.Id);
					if (eligibleSources.Count == 0) {
						string mappingStatus = PackageFeeds.MappingStatus(sources, mapping, sample.Id);
						SD.MainThread.InvokeAsyncAndForget(() => {
							if (!IsCurrent(generation)) return;
							foreach (ResolvedDependencyRow row in affectedRows) row.Health = mappingStatus;
						});
						continue;
					}
					NuGetPackageHealth health;
					try {
						health = await NuGetPackageHealthService.GetAsync(eligibleSources, sample.Id, sample.Version, cancellationToken).ConfigureAwait(false);
					} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
						return;
					} catch (Exception ex) {
						string failure = "Health scan failed: " + ex.Message;
						SD.MainThread.InvokeAsyncAndForget(() => {
							if (!IsCurrent(generation)) return;
							foreach (ResolvedDependencyRow row in affectedRows) row.Health = failure;
						});
						continue;
					}
					string text = health.Describe();
					SD.MainThread.InvokeAsyncAndForget(() => {
						if (!IsCurrent(generation)) return;
						foreach (ResolvedDependencyRow row in affectedRows) row.Health = text;
						if (health.HasWarnings) {
							HealthSummaries.Add(new PackageHealthSummaryRow(sample.Id, sample.Version, health, affectedRows.Select(row => row.Project)));
							RefreshHealthSummaries();
						}
					});
				}
			} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
				// A refresh or dialog close superseded this scan.
			} catch (Exception ex) {
				SD.MainThread.InvokeAsyncAndForget(() => { if (IsCurrent(generation)) Message = "Could not scan package health: " + ex.Message; });
			}
		}

		bool IsCurrent(int generation) => Volatile.Read(ref disposed) == 0 && Volatile.Read(ref readGeneration) == generation;

		public void Dispose()
		{
			Interlocked.Exchange(ref disposed, 1);
			Interlocked.Increment(ref readGeneration);
			scanCancellation.Cancel();
			scanCancellation.Dispose();
		}
	}

	public sealed class PackageConsolidationRow : ViewModelBase<PackageConsolidationRow>
	{
		public PackageConsolidationRow(string id, IEnumerable<ResolvedDependencyRow> rows)
		{
			Id = id;
			var references = rows.ToArray();
			References = references;
			var versions = references.Select(row => row.Version).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
			Versions = string.Join(", ", versions.OrderBy(version => version, StringComparer.OrdinalIgnoreCase));
			Projects = string.Join(", ", references.Select(row => row.Project).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(project => project, StringComparer.OrdinalIgnoreCase));
			CandidateVersion = versions.Select(version => NuGetVersion.TryParse(version, out var parsed) ? parsed : null).Where(version => version != null).OrderBy(version => version).LastOrDefault()?.ToNormalizedString() ?? string.Empty;
			ResolvedImpactPreview = string.Join(Environment.NewLine, references
				.OrderBy(row => row.Project, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Target, StringComparer.OrdinalIgnoreCase)
				.Select(row => row.Project + " (" + row.Target + ", " + row.VersionOrigin + "): " + row.Version + " → " + CandidateVersion));
		}
		public string Id { get; }
		public string Versions { get; }
		public string CandidateVersion { get; }
		internal IReadOnlyList<ResolvedDependencyRow> References { get; }
		/// <summary>Resolved direct references that would move to the candidate; this is not an edit or restore simulation.</summary>
		public string ResolvedImpactPreview { get; }
		public string Projects { get; }
		string candidateStatus = "Checking framework support…";
		public string CandidateStatus {
			get { return candidateStatus; }
			set { candidateStatus = value; OnPropertyChanged(model => model.CandidateStatus); }
		}
	}

	public sealed class CentralPackageVersionRow
	{
		public CentralPackageVersionRow(string propsFile, CentralPackageVersionsFile.Entry entry, IEnumerable<string> projects)
		{
			PropsFile = propsFile;
			Id = entry.Id;
			Version = entry.Version;
			Condition = entry.IsConditional ? entry.Condition : "All configurations";
			Projects = string.Join(", ", projects.OrderBy(project => project, StringComparer.OrdinalIgnoreCase));
		}
		public string PropsFile { get; }
		public string Id { get; }
		public string Version { get; }
		public string Condition { get; }
		public string Projects { get; }
	}

	public sealed class SourceMappingRow
	{
		public SourceMappingRow(string source, string pattern) { Source = source; Pattern = pattern; }
		public string Source { get; }
		public string Pattern { get; }
	}

	/// <summary>A solution-wide vulnerability/deprecation finding, grouped by resolved package identity.</summary>
	public sealed class PackageHealthSummaryRow
	{
		public PackageHealthSummaryRow(string id, string version, NuGetPackageHealth health, IEnumerable<string> projects)
		{
			Id = id;
			Version = version;
			Severity = health.HighestVulnerabilitySeverity;
			VulnerabilityCount = health.Vulnerabilities.Count;
			Deprecated = health.IsDeprecated ? "Yes" : string.Empty;
			Advisories = string.Join(", ", health.Vulnerabilities.Select(vulnerability => vulnerability.AdvisoryUrl.AbsoluteUri));
			RecommendedReplacement = health.AlternatePackage ?? string.Empty;
			Projects = string.Join(", ", projects.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(project => project, StringComparer.OrdinalIgnoreCase));
		}
		public string Id { get; }
		public string Version { get; }
		public string Severity { get; }
		public int VulnerabilityCount { get; }
		public string Deprecated { get; }
		public string Advisories { get; }
		public string RecommendedReplacement { get; }
		public string Projects { get; }
	}

	/// <summary>A row in the resolved dependency report, deliberately retaining its project and target context.</summary>
	public sealed class ResolvedDependencyRow : ViewModelBase<ResolvedDependencyRow>
	{
		public ResolvedDependencyRow(string project, string projectFile, string target, NuGetResolvedDependencyPackage package, string versionOrigin, IReadOnlyList<NuGet.Configuration.PackageSource> sources, NuGet.Configuration.PackageSourceMapping mapping, IReadOnlyList<(string Source, string Pattern)> mappingEntries, string mappingConfigFiles)
		{
			Project = project;
			ProjectFile = projectFile;
			Target = target;
			Id = package.Id;
			Version = package.Version;
			Kind = package.IsDirect ? "Direct" : "Transitive";
			VersionOrigin = package.IsDirect ? versionOrigin ?? "Version not declared" : "Transitive";
			Dependencies = package.Dependencies.Count == 0 ? string.Empty : string.Join(", ", package.Dependencies);
			Mapping = PackageFeeds.MappingFor(mapping, package.Id);
			MappingPattern = PackageSourceMappingRules.MappingPatternFor(mapping.IsEnabled, mappingEntries, package.Id);
			MappingStatus = PackageFeeds.MappingStatus(sources, mapping, package.Id);
			MappingConfigFiles = mappingConfigFiles;
		}

		public string Project { get; }
		public string ProjectFile { get; }
		public string Target { get; }
		public string Id { get; }
		public string Version { get; }
		public string Kind { get; }
		public string VersionOrigin { get; }
		public string Dependencies { get; }
		public string Mapping { get; }
		public string MappingPattern { get; }
		public string MappingStatus { get; }
		public string MappingConfigFiles { get; }
		string health = string.Empty;
		public string Health {
			get { return health; }
			set { health = value; OnPropertyChanged(model => model.Health); }
		}
	}
}
