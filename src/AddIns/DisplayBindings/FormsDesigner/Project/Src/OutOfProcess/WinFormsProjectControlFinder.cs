// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.OutOfProcess
{
	/// <summary>
	/// Finds the controls and non-visual components a WinForms project contributes to the Toolbox,
	/// from PE metadata only. Candidates are public concrete <c>Control</c> or <c>IComponent</c>
	/// types with a public parameterless constructor in the project output and its copy-local
	/// references. Like the in-process CustomComponentsSideTab, which
	/// skipped GAC assemblies, framework and runtime assemblies are ignored - they would only repeat
	/// the curated WinForms catalog. <c>[ToolboxItem(false)]</c>,
	/// <c>[DesignTimeVisible(false)]</c> types, and <c>Form</c> subclasses (top-level windows) are
	/// skipped. One instance remembers what it returned and each file's
	/// timestamp, so reopening a form neither rescans an unchanged assembly nor repeats an item.
	/// </summary>
	public sealed class WinFormsProjectControlFinder
	{
		const string FormBase = "System.Windows.Forms.Form";

		static readonly HashSet<string> frameworkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
			"Accessibility", "mscorlib", "netstandard", "WindowsBase", "WindowsFormsIntegration",
			"PresentationCore", "PresentationFramework", "UIAutomationClient", "UIAutomationProvider", "UIAutomationTypes"
		};

		readonly Dictionary<string, DateTime> scanned = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
		readonly HashSet<string> returned = new HashSet<string>(StringComparer.Ordinal);

		/// <summary>Whether a copy-local file is part of a framework or runtime rather than the
		/// project's own code or a third-party control library.</summary>
		public static bool IsFrameworkAssembly(string path)
		{
			var name = Path.GetFileNameWithoutExtension(path);
			return frameworkNames.Contains(name)
				|| name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
				|| name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
				|| name.StartsWith("OpenAvalon.", StringComparison.OrdinalIgnoreCase)
				|| name.StartsWith("Libre", StringComparison.OrdinalIgnoreCase)
				|| name.StartsWith("ProGpu", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>Controls not returned before, as (category = assembly file name, control).
		/// <paramref name="winFormsAssemblyPath"/> lets the metadata walk follow a base chain into
		/// System.Windows.Forms when the output directory does not carry it. Of an assembly that its NuGet package describes for the Toolbox,
		/// only the listed controls are returned, with their <see cref="ToolboxMetadataDiscovery.ControlInfo.PackageGroup"/>.</summary>
		public IReadOnlyList<(string Category, ToolboxMetadataDiscovery.ControlInfo Control)> FindNew(
			string projectAssemblyPath, IEnumerable<string> referencedAssemblyPaths, string winFormsAssemblyPath, string projectFileName = "")
		{
			var all = new[] { projectAssemblyPath }.Concat(referencedAssemblyPaths)
				.Where(path => !String.IsNullOrEmpty(path) && File.Exists(path))
				.ToList();
			// Project output normally copy-locals WinForms but not necessarily the BCL assembly that
			// owns Component. Both are opened as metadata only, never loaded as project code.
			var references = all.Append(winFormsAssemblyPath).Append(typeof(System.ComponentModel.Component).Assembly.Location)
				.Where(path => !String.IsNullOrEmpty(path)).ToList();
			var result = new List<(string, ToolboxMetadataDiscovery.ControlInfo)>();
			var packages = PackageToolboxManifests.Find(projectFileName, PackageToolboxManifests.WindowsForms);
			// The names of WebView2 and other packages begin like those of the framework.
			foreach (var assembly in all.Where(path => !IsFrameworkAssembly(path) || packages.ContainsKey(Path.GetFileNameWithoutExtension(path)))) {
				var stamp = File.GetLastWriteTimeUtc(assembly);
				if (scanned.TryGetValue(assembly, out var previous) && previous == stamp)
					continue;
				scanned[assembly] = stamp;
				try {
					var category = Path.GetFileNameWithoutExtension(assembly);
					var forms = new HashSet<string>(ToolboxMetadataDiscovery.Discover(assembly, references, FormBase, FormBase)
						.Select(control => control.FullName), StringComparer.Ordinal);
					var groups = packages.GetValueOrDefault(category);
					// The controls, then the components. Vendors hide what their package lists, so that it is not found a second time.
					var found = ToolboxMetadataDiscovery.Discover(assembly, references,
							ToolboxMetadataDiscovery.WinFormsControlBase, ToolboxMetadataDiscovery.WinFormsUserControlBase)
						.Concat(ToolboxMetadataDiscovery.Discover(assembly, references,
							ToolboxMetadataDiscovery.ComponentBase, ToolboxMetadataDiscovery.WinFormsUserControlBase, ToolboxMetadataDiscovery.ComponentInterface))
						.Where(control => control.HasPublicDefaultConstructor && !forms.Contains(control.FullName)
							&& (groups?.ContainsKey(control.FullName) == true || !control.IsHiddenFromToolbox && control.IsDesignTimeVisible))
						.DistinctBy(control => control.FullName).ToList();
					foreach (var control in PackageToolboxManifests.Select(found, groups))
						if (returned.Add(category + "|" + control.FullName))
							result.Add((category, control));
				} catch (Exception exception) when (exception is IOException or BadImageFormatException or UnauthorizedAccessException) {
					// A native or locked file in the output directory contributes nothing.
				}
			}
			return result;
		}
	}
}
