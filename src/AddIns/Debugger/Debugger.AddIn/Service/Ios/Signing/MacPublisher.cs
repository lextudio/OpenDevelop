#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Publishing;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>What a project says about its Mac application.</summary>
	/// <param name="Framework">The target framework to publish.</param>
	/// <param name="SdkMakesBundle">The project's SDK makes the application; otherwise it is put together here from the published files.</param>
	public sealed record MacProject(string Id, string Title, string Version, string Build, string File, string AssemblyName, string Framework, bool SdkMakesBundle, bool IsUno,
		string? Icon, string MinimumSystem, string? InfoPlist, string? Entitlements, string? DiskImageScript)
	{
		static readonly string[] properties = { "ApplicationId", "ApplicationTitle", "ApplicationDisplayVersion", "ApplicationVersion", "Version", "AssemblyName",
			"UsingUnoSdk", "SupportsMacOSAppBundle", "MacOSAppIcon", "MacOSMinimumSystemVersion", "MacOSInfoPlist", "MacOSEntitlements", "MacOSDiskImageScript", "UnoMacOSCustomInfoPlist", "UnoMacOSEntitlements" };

		public static MacProject Read(MSBuildBasedProject project, string framework)
		{
			var values = project.GetEvaluatedProperties("Release", null, framework, properties);
			return Create(project.FileName, framework, name => values[name].Value ?? string.Empty);
		}

		/// <summary>The first one without a system, or Uno's for desktops; with OpenAvalon also the one for Windows, which runs on all.</summary>
		public static string? ChooseFramework(string frameworks, bool isOpenAvalon = false)
		{
			string[] all = frameworks.Split(';', StringSplitOptions.TrimEntries);
			return all.FirstOrDefault(framework => Regex.IsMatch(framework, @"^net([5-9]|\d\d+)\.\d+(-desktop\d*(\.\d+)*)?$"))
				?? (isOpenAvalon ? all.FirstOrDefault(framework => Regex.IsMatch(framework, @"^net\d+\.\d+-windows")) : null);
		}

		public static MacProject Create(string file, string framework, Func<string, string> get)
		{
			string folder = Path.GetDirectoryName(file)!;
			string assembly = Or(get("AssemblyName"), Path.GetFileNameWithoutExtension(file));
			bool isUno = get("UsingUnoSdk").Equals("true", StringComparison.OrdinalIgnoreCase);
			// Apple takes three numbers; the rest of a version such as 1.2.0-beta.1 is for people
			string version = Regex.Match(Or(get("ApplicationDisplayVersion"), get("Version")), @"^\d+(\.\d+){0,2}") is { Success: true } match ? match.Value : "1.0.0";
			return new MacProject(Or(get("ApplicationId"), PublishFields.SuggestId(assembly, "com.example")), Or(get("ApplicationTitle"), assembly), version, Or(get("ApplicationVersion"), "1"),
				file, assembly, framework, isUno || get("SupportsMacOSAppBundle").Equals("true", StringComparison.OrdinalIgnoreCase), isUno,
				Find("MacOSAppIcon", "AppIcon.icns"), Or(get("MacOSMinimumSystemVersion"), "14.0"),
				isUno && get("UnoMacOSCustomInfoPlist").Length > 0 ? null : Find("MacOSInfoPlist", "Info.plist"), Find(isUno ? "UnoMacOSEntitlements" : "MacOSEntitlements", "Entitlements.plist"),
				Find("MacOSDiskImageScript", "make-dmg.sh"));

			static string Or(string value, string otherwise) => value.Trim() is { Length: > 0 } text ? text : otherwise;

			// What a property names, or a file with its usual name
			string? Find(string property, string name)
			{
				string path = Path.GetFullPath(get(property).Trim() is { Length: > 0 } named ? named.Replace('\\', '/') : Path.Combine("Platforms", "macOS", name), folder);
				return System.IO.File.Exists(path) ? path : null;
			}
		}

		/// <summary>What dotnet publish needs beside the project's own properties.</summary>
		public IReadOnlyList<string> CreateProperties()
		{
			var found = new List<string>();
			if (SdkMakesBundle)
				found.Add(PublishRun.Property("PackageFormat", "app"));
			if (IsUno && InfoPlist != null)
				found.Add(PublishRun.Property("UnoMacOSCustomInfoPlist", InfoPlist));
			return found;
		}
	}

	/// <summary>Builds a project for release and makes a Mac application of it.</summary>
	public static class MacPublisher
	{
		/// <returns>The application, in the folder of the run.</returns>
		/// <exception cref="PublishException">With a text for the user.</exception>
		public static async Task<string> PublishAsync(MacProject project, PublishRun run, CancellationToken cancellationToken)
		{
			string output = await run.PublishAsync(project.Framework, run.Values[PublishFields.Runtime], project.CreateProperties()).ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
			// The name in the Finder and of the disk image is that of the folder
			string application = Path.Combine(run.WorkFolder, Regex.Replace(project.Title, "[/:]", "-") + ".app");
			if (project.SdkMakesBundle) {
				string made = Directory.EnumerateDirectories(output, "*.app").FirstOrDefault() ?? throw new IosSigningException("${res:Debugger.MacSigning.Error.NoBundle}");
				Directory.Move(made, application);
			} else {
				await CreateBundleAsync(project, output, application, cancellationToken).ConfigureAwait(false);
			}
			return application;
		}

		/// <summary>The published files become the program's folder of the application, with a list of what macOS wants to know.</summary>
		public static async Task CreateBundleAsync(MacProject project, string published, string application, CancellationToken cancellationToken)
		{
			if (!File.Exists(Path.Combine(published, project.AssemblyName)))
				throw new IosSigningException("${res:Debugger.MacSigning.Error.NoBundle}");
			string contents = Directory.CreateDirectory(Path.Combine(application, "Contents")).FullName;
			string resources = Directory.CreateDirectory(Path.Combine(contents, "Resources")).FullName;
			Directory.Move(published, Path.Combine(contents, "MacOS"));
			foreach (string symbols in Directory.EnumerateFiles(Path.Combine(contents, "MacOS"), "*.pdb", SearchOption.AllDirectories).ToList())
				File.Delete(symbols);
			if (project.Icon != null)
				File.Copy(project.Icon, Path.Combine(resources, "AppIcon.icns"));
			await File.WriteAllTextAsync(Path.Combine(contents, "Info.plist"), CreateInfo(project, project.InfoPlist == null ? null : await File.ReadAllTextAsync(project.InfoPlist, cancellationToken).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
		}

		/// <param name="custom">The user's own list: its keys win.</param>
		public static string CreateInfo(MacProject project, string? custom)
		{
			var values = new List<(string Key, XElement Value)> {
				Text("CFBundleIdentifier", project.Id), Text("CFBundleName", project.Title), Text("CFBundleDisplayName", project.Title), Text("CFBundleExecutable", project.AssemblyName),
				Text("CFBundleShortVersionString", project.Version), Text("CFBundleVersion", project.Build), Text("CFBundlePackageType", "APPL"), Text("CFBundleInfoDictionaryVersion", "6.0"),
				Text("LSMinimumSystemVersion", project.MinimumSystem), Text("NSPrincipalClass", "NSApplication"), ("NSHighResolutionCapable", new XElement("true")),
			};
			if (project.Icon != null)
				values.Add(Text("CFBundleIconFile", "AppIcon"));
			if (custom != null) {
				try {
					// Without the document type, which names a file at apple.com
					var dict = XElement.Parse(custom[Math.Max(0, custom.IndexOf("<plist", StringComparison.Ordinal))..]).Element("dict");
					foreach (var key in dict?.Elements("key") ?? Enumerable.Empty<XElement>()) {
						if (key.ElementsAfterSelf().FirstOrDefault() is not { } value)
							continue;
						values.RemoveAll(known => known.Key == key.Value);
						values.Add((key.Value, new XElement(value)));
					}
				} catch (System.Xml.XmlException ex) {
					throw new IosSigningException("${res:Debugger.MacSigning.Error.Tool}", "Info.plist: " + ex.Message);
				}
			}
			var plist = new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict", values.SelectMany(value => new[] { new XElement("key", value.Key), value.Value })));
			return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" + plist + "\n";

			static (string, XElement) Text(string key, string value) => (key, new XElement("string", value));
		}

		/// <summary>Files for the user's own wishes, with what the wizard would use; those that are there stay as they are.</summary>
		/// <returns>The files to open.</returns>
		public static IReadOnlyList<string> CreateCustomFiles(MacProject project)
		{
			string folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(project.File)!, "Platforms", "macOS")).FullName;
			return new[] {
				Write(project.InfoPlist, "Info.plist", """
					<?xml version="1.0" encoding="UTF-8"?>
					<!-- What is here is added to the generated list, or wins over it. -->
					<plist version="1.0">
					<dict>
						<key>NSHumanReadableCopyright</key>
						<string></string>
					</dict>
					</plist>

					"""),
				Write(project.Entitlements, "Entitlements.plist", "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + MacNotarization.CreateEntitlements(string.Empty) + "\n"),
			};

			string Write(string? existing, string name, string text)
			{
				string path = existing ?? Path.Combine(folder, name);
				if (!File.Exists(path))
					File.WriteAllText(path, text);
				return path;
			}
		}
	}
}
