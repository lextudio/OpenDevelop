// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>
	/// Finds the controls that a WPF project and its references contribute to the Toolbox, from PE metadata only: public concrete
	/// <c>FrameworkElement</c> types with a public parameterless constructor. The assemblies of WPF and of the runtime are left out,
	/// as well as types with <c>[ToolboxItem(false)]</c> and windows and pages, which no element can contain. One instance remembers
	/// what it returned and each file's timestamp, so that opening another page neither reads an unchanged assembly again nor
	/// repeats an item.
	/// </summary>
	sealed class WpfProjectControlFinder
	{
		static readonly string[] basesThatCannotBePlaced = { "System.Windows.Window", "System.Windows.Controls.Page" };

		static readonly HashSet<string> frameworkNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
			"Accessibility", "mscorlib", "netstandard", "WindowsBase", "WindowsFormsIntegration", "ReachFramework",
			"UIAutomationClient", "UIAutomationClientSideProviders", "UIAutomationProvider", "UIAutomationTypes"
		};

		static readonly string[] frameworkPrefixes = { "System.", "Microsoft.", "Presentation", "OpenAvalon.", "Libre", "ProGpu" };

		readonly Dictionary<string, DateTime> scanned = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
		readonly HashSet<string> returned = new HashSet<string>(StringComparer.Ordinal);

		static bool IsFrameworkAssembly(string path)
		{
			var name = Path.GetFileNameWithoutExtension(path);
			return frameworkNames.Contains(name) || frameworkPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>The controls that were not returned before. Reads files, so call it on another thread than that of the workbench.</summary>
		public IReadOnlyList<ToolboxMetadataDiscovery.ControlInfo> FindNew(string projectAssemblyPath, IEnumerable<string> referencedAssemblyPaths)
		{
			var all = new[] { projectAssemblyPath }.Concat(referencedAssemblyPaths).Where(File.Exists).ToList();
			// Only an application that brings its own WPF has these beside its output.
			var references = all.Concat(new[] { typeof(System.Windows.FrameworkElement), typeof(System.Windows.UIElement), typeof(System.Windows.DependencyObject) }
				.Select(type => type.Assembly.Location).Where(path => path.Length > 0)).ToList();
			var result = new List<ToolboxMetadataDiscovery.ControlInfo>();
			lock (scanned)
			{
				foreach (var assembly in all.Where(path => !IsFrameworkAssembly(path)))
				{
					try
					{
						var stamp = File.GetLastWriteTimeUtc(assembly);
						if (scanned.TryGetValue(assembly, out var previous) && previous == stamp)
							continue;
						var controls = ToolboxMetadataDiscovery.Discover(assembly, references)
							.Where(control => control.HasPublicDefaultConstructor && !control.IsHiddenFromToolbox).ToList();
						if (controls.Count > 0)
						{
							var notPlaceable = basesThatCannotBePlaced.SelectMany(name => ToolboxMetadataDiscovery.Discover(assembly, references, name))
								.Select(control => control.FullName).ToHashSet(StringComparer.Ordinal);
							result.AddRange(controls.Where(control => !notPlaceable.Contains(control.FullName) && returned.Add(control.AssemblyName + "|" + control.FullName)));
						}
						scanned[assembly] = stamp;
					}
					catch (Exception exception) when (exception is IOException or BadImageFormatException or UnauthorizedAccessException)
					{
						// A native file, or one that a build is writing: it is read again next time.
					}
				}
			}
			return result;
		}
	}
}
