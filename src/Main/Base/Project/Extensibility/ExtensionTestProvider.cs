using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Testing;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// An extension's <see cref="TestProvider"/>, which may run in the extension's own process, as the Unit Tests pad sees it.
	/// The pad's add-in adapts it to its test model; this side only finds the providers and carries the calls.
	/// </summary>
	public sealed class ExtensionTestProvider
	{
		/// <summary>The AddIn tree path of the TestProvider codons.</summary>
		public const string AddInPath = "/SharpDevelop/UnitTesting/TestProviders";

		/// <summary>Asks a provider for a project's tests; installed at startup next to the other extension factories.</summary>
		public static Func<Type, TestDiscoveryContext, CancellationToken, Task<IReadOnlyList<TestItem>>> DiscoverFactory { get; set; }

		/// <summary>Has a provider run tests: the provider type, the run id its reports carry, the project, the ids, debug.</summary>
		public static Func<Type, string, string, IReadOnlyList<string>, bool, CancellationToken, Task> RunFactory { get; set; }

		/// <summary>Raised, on any thread, when an extension says the tests of a project (its full path) changed.</summary>
		public static event EventHandler<string> TestsInvalidated;

		static readonly ConcurrentDictionary<string, Action<TestRunEventInfo>> runs = new(StringComparer.Ordinal);

		readonly Func<Type> findType;
		readonly string[] projectExtensions;
		readonly string[] folderMarkers;

		public ExtensionTestProvider(Func<Type> findType, string displayName, string projectExtensions, string folderMarkers = null)
		{
			this.findType = findType ?? throw new ArgumentNullException(nameof(findType));
			DisplayName = displayName ?? string.Empty;
			this.projectExtensions = (projectExtensions ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);
			this.folderMarkers = (folderMarkers ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);
		}

		/// <summary>Whether the provider serves the folder workspace <paramref name="folder"/>: it has one of the provider's markers.</summary>
		public bool AppliesToFolder(string folder)
			=> folderMarkers.Length > 0 && ICSharpCode.SharpDevelop.Project.FolderWorkspace.FindMarker(folder, folderMarkers) != null;

		/// <summary>The provider for the folder workspace <paramref name="folder"/>, or null.</summary>
		public static ExtensionTestProvider FindForFolder(string folder)
		{
			if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
				return null;
			return AddInTree.BuildItems<ExtensionTestProvider>(AddInPath, null, false).FirstOrDefault(p => p.AppliesToFolder(folder));
		}

		/// <summary>The test framework's name, such as pytest.</summary>
		public string DisplayName { get; }

		/// <summary>Whether the provider serves the project file <paramref name="projectPath"/>.</summary>
		public bool AppliesTo(string projectPath)
			=> projectPath != null && projectExtensions.Contains(Path.GetExtension(projectPath), StringComparer.OrdinalIgnoreCase);

		/// <summary>The provider for <paramref name="projectPath"/>, or null.</summary>
		public static ExtensionTestProvider Find(string projectPath)
		{
			if (projectPath == null)
				return null;
			return AddInTree.BuildItems<ExtensionTestProvider>(AddInPath, null, false).FirstOrDefault(p => p.AppliesTo(projectPath));
		}

		public Task<IReadOnlyList<TestItem>> DiscoverAsync(string projectPath, CancellationToken cancellationToken)
		{
			var discover = DiscoverFactory ?? throw new InvalidOperationException("Extension test providers are not available.");
			return discover(findType(), new TestDiscoveryContext(projectPath), cancellationToken);
		}

		/// <summary>
		/// Runs tests; <paramref name="report"/> receives the provider's reports, on any thread, until the returned task ends.
		/// </summary>
		public async Task RunAsync(string projectPath, IReadOnlyList<string> testIds, bool debug, Action<TestRunEventInfo> report, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(report);
			var run = RunFactory ?? throw new InvalidOperationException("Extension test providers are not available.");
			string runId = Guid.NewGuid().ToString("N");
			runs[runId] = report;
			try {
				await run(findType(), runId, projectPath, testIds ?? Array.Empty<string>(), debug, cancellationToken).ConfigureAwait(false);
			} finally {
				runs.TryRemove(runId, out _);
			}
		}

		/// <summary>Passes a provider's report to the run it belongs to; one of a run that ended is dropped.</summary>
		public static void Dispatch(TestRunEventInfo runEvent)
		{
			if (runEvent != null && runs.TryGetValue(runEvent.RunId, out var report))
				report(runEvent);
		}

		/// <summary>Tells the pad that the tests of <paramref name="projectPath"/> changed.</summary>
		public static void Invalidate(string projectPath) => TestsInvalidated?.Invoke(null, projectPath);
	}

	/// <summary>Creates the IDE's view of an extension's test provider.</summary>
	/// <attribute name="class" use="required">Name of the TestProvider class.</attribute>
	/// <attribute name="displayName" use="required">The test framework's name.</attribute>
	/// <attribute name="projectExtensions" use="required">Semicolon-separated project file extensions, with their dots.</attribute>
	/// <attribute name="folderMarkers" use="optional">Semicolon-separated file names that make a folder workspace the provider's.</attribute>
	/// <usage>Only in /SharpDevelop/UnitTesting/TestProviders</usage>
	/// <returns>An ExtensionTestProvider.</returns>
#pragma warning disable OD0001 // The IDE's own codon, written by the manifest generator.
	public sealed class TestProviderDoozer : IDoozer
#pragma warning restore OD0001
	{
		public bool HandleConditions => false;

		public object BuildItem(BuildItemArgs args)
		{
			Codon codon = args.Codon;
			return new ExtensionTestProvider(
				() => codon.AddIn.FindType(codon["class"]) ?? throw new InvalidOperationException("Cannot find the class of test provider " + codon.Id),
				codon.Properties["displayName"],
				codon.Properties["projectExtensions"],
				codon.Properties["folderMarkers"]);
		}
	}
}
