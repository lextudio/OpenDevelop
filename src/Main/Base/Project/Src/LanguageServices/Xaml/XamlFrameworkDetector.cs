using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.LanguageServices.Xaml
{
	public enum XamlFrameworkKind { Unknown, Wpf, WinUI, Uno }

	/// <summary>
	/// The runtime that owns the project's UI type identities. This is deliberately separate
	/// from <see cref="XamlFrameworkKind"/>: both LibreWPF and Microsoft WPF use WPF markup,
	/// but their controls must never be loaded by the same design host.
	/// </summary>
	public enum XamlRuntimeKind { Unknown, LibreWpf, MicrosoftWpf, MicrosoftWinUI, Uno }

	public sealed class XamlFrameworkContext
	{
		public XamlFrameworkContext(XamlFrameworkKind kind, string projectFileName, string evidence)
			: this(kind, XamlRuntimeKind.Unknown, projectFileName, evidence) { }

		public XamlFrameworkContext(XamlFrameworkKind kind, XamlRuntimeKind runtime, string projectFileName, string evidence)
		{
			Kind = kind;
			Runtime = runtime;
			ProjectFileName = projectFileName;
			Evidence = evidence;
		}
		public XamlFrameworkKind Kind { get; }
		public XamlRuntimeKind Runtime { get; }
		public string ProjectFileName { get; }
		public string Evidence { get; }
	}

	/// <summary>Single routing authority shared by XAML designers and language-service hosts.</summary>
	public static class XamlFrameworkDetector
	{
		public static XamlFrameworkContext Detect(string xamlFileName)
		{
			if (string.IsNullOrEmpty(xamlFileName)) return Unknown("No file name");
			// The runtime is a property of the project, never of the markup: WPF, LibreWPF, WinUI and
			// Uno XAML look alike. Only a project loaded in the open solution (the Projects pad) counts;
			// a project file merely sitting nearby on disk may not be the one that builds this file.
			var project = FindOwningProject(xamlFileName);
			if (project == null)
				return Unknown(ResourceText.Get("Xaml.Unavailable.NoProject", "No project in the open solution contains this file"));
			var context = DetectProjectFile(project.FileName);
			// The project file may say nothing itself: the property can come from Directory.Build.props or an import.
			if (context.Runtime == XamlRuntimeKind.Unknown && project is MSBuildBasedProject evaluated) {
				if (IsTrue(evaluated.GetEvaluatedProperty("UseWinUI")))
					return new XamlFrameworkContext(XamlFrameworkKind.WinUI, XamlRuntimeKind.MicrosoftWinUI, context.ProjectFileName, "Evaluated UseWinUI property");
				if (IsTrue(evaluated.GetEvaluatedProperty("UseWPF")))
					return new XamlFrameworkContext(XamlFrameworkKind.Wpf, XamlRuntimeKind.MicrosoftWpf, context.ProjectFileName, "Evaluated UseWPF property");
			}
			return context;
		}

		public static XamlFrameworkContext DetectProjectFile(string projectFileName)
		{
			if (string.IsNullOrEmpty(projectFileName) || !File.Exists(projectFileName))
				return Unknown(ResourceText.Get("Xaml.Unavailable.NoProjectFile", "Project file is unavailable"), projectFileName);
			try {
				var document = XDocument.Load(projectFileName, LoadOptions.None);
				var root = document.Root;
				var sdk = (string)root?.Attribute("Sdk") ?? string.Join(";", root?.Elements().Where(e => e.Name.LocalName == "Sdk").Select(e => (string)e.Attribute("Name")) ?? Array.Empty<string>());
				var packages = root?.Descendants().Where(e => e.Name.LocalName == "PackageReference")
					.Select(e => (string)e.Attribute("Include") ?? (string)e.Attribute("Update") ?? "").ToArray() ?? Array.Empty<string>();
				var properties = root?.Descendants().Where(e => e.Parent?.Name.LocalName == "PropertyGroup")
					.GroupBy(e => e.Name.LocalName, StringComparer.OrdinalIgnoreCase)
					.ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase);

				bool HasPackage(string prefix) => packages.Any(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
				if (sdk.Contains("Uno.Sdk", StringComparison.OrdinalIgnoreCase) || HasPackage("Uno.WinUI") || HasPackage("Uno.UI"))
					return new XamlFrameworkContext(XamlFrameworkKind.Uno, XamlRuntimeKind.Uno, projectFileName, "Uno SDK/package");
				if (HasPackage("Microsoft.WindowsAppSDK") || HasPackage("Microsoft.UI.Xaml")
				    || properties.TryGetValue("UseWinUI", out var useWinUI) && IsTrue(useWinUI))
				{
					// A WinUI document is served only by the Microsoft WinUI runtime host. It is
					// never re-identified as Uno just because Microsoft WinUI cannot run on this
					// platform: doing so silently swapped the framework identity and rendered a
					// native WinUI page through the Uno compatibility host. When the WinUI
					// host is unavailable the designer must say exactly that (see
					// WinUIXamlHost.StatusText) instead of falling back to another runtime.
					return new XamlFrameworkContext(XamlFrameworkKind.WinUI, XamlRuntimeKind.MicrosoftWinUI, projectFileName, "Windows App SDK/WinUI property or package");
				}
				// OpenAvalon.Sdk builds with WPF unless the project switches it off (a Windows Forms project does).
				if (sdk.Contains("OpenAvalon.Sdk", StringComparison.OrdinalIgnoreCase)
				    && !(properties.TryGetValue("UseWPF", out var openAvalonWpf) && openAvalonWpf.Trim().Equals("false", StringComparison.OrdinalIgnoreCase)))
					return new XamlFrameworkContext(XamlFrameworkKind.Wpf, XamlRuntimeKind.LibreWpf, projectFileName, "OpenAvalon SDK");
				// Its predecessor: existing projects may still name it.
				if (sdk.Contains("LibreWPF.Sdk", StringComparison.OrdinalIgnoreCase))
					return new XamlFrameworkContext(XamlFrameworkKind.Wpf, XamlRuntimeKind.LibreWpf, projectFileName, "LibreWPF SDK");
				if (properties.TryGetValue("UseWPF", out var useWpf) && IsTrue(useWpf))
				{
					// A Microsoft WPF project stays Microsoft WPF on every OS. It is never
					// re-identified as LibreWPF because Microsoft WPF cannot run here: the designer
					// reports that this OS cannot design it instead (the same rule as WinUI above).
					return new XamlFrameworkContext(XamlFrameworkKind.Wpf, XamlRuntimeKind.MicrosoftWpf, projectFileName, "WPF property");
				}
				return Unknown(ResourceText.Get("Xaml.Unavailable.NoFramework", "Project has no recognized XAML framework marker"), projectFileName);
			} catch (Exception ex) {
				return Unknown(string.Format(ResourceText.Get("Xaml.Unavailable.ProjectUnreadable", "Project parse failed: {0}"), ex.Message), projectFileName);
			}
		}

		static IProject FindOwningProject(string fileName)
		{
			var projectService = SD.GetService<IProjectService>();
			if (projectService?.CurrentSolution == null)
				return null;
			// The project that actually includes the file first: a linked item
			// (<Page Include="..\other\X.xaml" Link="..."/>) lives outside its project's directory,
			// and the directory fallback below would attribute it to whichever project sits there.
			var containing = projectService.FindProjectContainingFile(FileName.Create(fileName));
			if (containing != null)
				return containing;
			return projectService.CurrentSolution.Projects
				.Where(p => p.Directory != null && fileName.StartsWith(p.Directory.ToString(), StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(p => p.Directory.ToString().Length).FirstOrDefault();
		}
		/// <summary>Whether a design host for <paramref name="runtime"/> can run on this OS: the
		/// Microsoft WPF and WinUI runtimes exist only on Windows.</summary>
		public static bool IsRuntimeSupportedOnThisOS(XamlRuntimeKind runtime)
			=> OperatingSystem.IsWindows() || (runtime != XamlRuntimeKind.MicrosoftWpf && runtime != XamlRuntimeKind.MicrosoftWinUI);

		static bool IsTrue(string value) => string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
		static XamlFrameworkContext Unknown(string evidence, string project = null) => new(XamlFrameworkKind.Unknown, XamlRuntimeKind.Unknown, project, evidence);
	}
}
