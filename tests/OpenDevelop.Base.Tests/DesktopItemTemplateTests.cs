using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Templates;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The items of WPF and Windows Forms in New Item: windows, controls, pages, resource dictionaries and forms.</summary>
public sealed class DesktopItemTemplateTests : IDisposable
{
	static readonly string Bundled = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "Main", "SharpDevelop", "Templates", "Bundled");
	static readonly string[] Wpf = ["WpfPage", "WpfResourceDictionary", "WpfUserControl", "WpfWindow"], Forms = ["FormsForm", "FormsUserControl"];

	readonly string engine = "opendevelop-test-" + Guid.NewGuid().ToString("N");
	readonly string directory = Directory.CreateTempSubdirectory("opendevelop-items-").FullName;

	public void Dispose()
	{
		Directory.Delete(directory, recursive: true);
		string store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".templateengine", engine);
		if (Directory.Exists(store))
			Directory.Delete(store, recursive: true);
	}

	TemplateDiscoveryService Open(Dictionary<string, string> properties, string folder = "") => new(TemplateEngineHost.Create(engine,
		new ProductTemplatePackages(() => Directory.GetDirectories(Bundled).Where(path => Wpf.Concat(Forms).Any(Path.GetFileName(path)!.StartsWith)).ToArray()),
		project: new ProjectBindSource(name => properties.GetValueOrDefault(name)) { Folder = folder }));

	static string Kind(TemplateSummary template) => template.Identity.Split('.')[2];

	[Theory]
	[InlineData("C#", "UseWPF", "WpfPage WpfUserControl WpfWindow WpfResourceDictionary")]
	[InlineData("VB", "UseWPF", "WpfPage WpfUserControl WpfWindow WpfResourceDictionary")]
	[InlineData("C#", "UseWindowsForms", "FormsForm FormsUserControl")]
	[InlineData("VB", "UseWindowsForms", "FormsForm FormsUserControl")]
	[InlineData("C#", "", "")] // a console program
	[InlineData("F#", "UseWPF", "WpfResourceDictionary")]
	[InlineData(null, "", "")] // no project
	public async Task AreOffered_WhereTheProjectHasTheFramework(string? language, string property, string expected)
	{
		using var service = Open([]);
		var templates = (await service.GetInstalledTemplatesAsync(TestContext.Current.CancellationToken)).Where(template => template.RequiredProperty != null).ToArray();
		Assert.Equal(11, templates.Length);
		// New Item shows every other parameter as an option.
		Assert.All(templates, template => Assert.All(template.TemplateParameters, parameter => Assert.True(parameter.IsName || parameter.Name is "language" or "type", parameter.Name)));
		var other = new TemplateSummary("class", "class", "Aa", null, new Dictionary<string, string> { ["language"] = "C#" }, null, [], []);

		var offered = TemplateSummary.OrderItemsFor(language, templates.Append(other), name => name == property).ToArray();

		Assert.Equal(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(), offered.SkipLast(1).Select(Kind).Order());
		Assert.Same(other, offered[^1]);
		if (language is "C#" or "VB")
			Assert.All(offered.SkipLast(1), template => Assert.True(template.Language is null || template.IsFor(language)));
	}

	[Fact]
	public async Task HaveATextAsNameAndDescription_AndAProposedName()
	{
		var texts = XDocument.Load(Path.Combine(ProductCopyrightTests.RepositoryRoot(), "data", "resources", "StringResources.resx"))
			.Root!.Elements("data").Select(data => (string)data.Attribute("name")!).ToHashSet();
		foreach (string file in Directory.GetDirectories(Bundled).Where(path => Wpf.Concat(Forms).Any(Path.GetFileName(path)!.StartsWith)).Select(path => Path.Combine(path, ".template.config", "template.json")))
			foreach (string key in new[] { "name", "description" }) {
				string text = Regex.Match(File.ReadAllText(file), $@"""{key}"": ""(.*)""").Groups[1].Value;
				Assert.Contains(Assert.Single(Regex.Matches(text, @"^\$\{res:(.+)\}$")).Groups[1].Value, texts);
			}

		using var service = Open([]);
		var templates = await service.GetInstalledTemplatesAsync(TestContext.Current.CancellationToken);
		foreach (var (kind, name) in new[] { ("WpfWindow", "Window1"), ("WpfUserControl", "UserControl1"), ("WpfPage", "Page1"), ("WpfResourceDictionary", "Dictionary1"), ("FormsForm", "Form1"), ("FormsUserControl", "UserControl1") })
			Assert.All(templates.Where(template => template.RequiredProperty != null && Kind(template) == kind), template => Assert.Equal(name, template.DefaultName));
	}

	[Theory]
	[InlineData("", "My.App")]
	[InlineData(".", "My.App")]
	[InlineData("Views/Main pages", "My.App.Views.Main_pages")]
	[InlineData("Views\\2D", "My.App.Views._2D")]
	public async Task Namespace_IsThatOfTheProjectAndTheFolder(string folder, string expected)
	{
		using var service = Open(new() { ["RootNamespace"] = "My.App" }, folder);
		var templates = await service.GetInstalledTemplatesAsync(TestContext.Current.CancellationToken);

		await Add(service, templates.Single(template => template.Identity == "OpenDevelop.Templates.WpfWindow.CSharp.Item"), "my-window", directory);
		Assert.Contains($"x:Class=\"{expected}.my_window\"", Read("my-window.xaml"));
		Assert.Contains($"clr-namespace:{expected}\"", Read("my-window.xaml"));
		Assert.Contains($"namespace {expected};", Read("my-window.xaml.cs"));
		Assert.Contains("partial class my_window : Window", Read("my-window.xaml.cs"));

		// The Visual Basic compiler puts the root namespace before every name.
		await Add(service, templates.Single(template => template.Identity == "OpenDevelop.Templates.WpfWindow.VisualBasic.Item"), "Other", directory);
		Assert.Contains("x:Class=\"Other\"", Read("Other.xaml"));
		Assert.Contains("clr-namespace:My.App\"", Read("Other.xaml"));
		Assert.Contains("Class Other", Read("Other.xaml.vb"));
	}

	string Read(string file) => File.ReadAllText(Path.Combine(directory, file));

	static async Task<string[]> Add(TemplateDiscoveryService service, TemplateSummary template, string name, string target)
	{
		var result = await service.InstantiateAsync(template, name, target, null, TestContext.Current.CancellationToken);
		Assert.True(result.Success, result.ErrorMessage);
		return result.PrimaryOutputPaths.Select(path => Path.GetFileName(path)!).ToArray();
	}

	// Each item in a project of Microsoft and of OpenAvalon, and the compiler takes it.
	[Theory]
	[InlineData("Microsoft", "C#", true, true)]
	[InlineData("Microsoft", "C#", true, true, "9.0")] // no namespace of a file, and nothing imported by itself
	[InlineData("Microsoft", "VB", true, true)]
	[InlineData("OpenAvalon", "C#", true, false)]
	[InlineData("OpenAvalon", "C#", false, true)]
	[InlineData("OpenAvalon", "VB", true, true)]
	public async Task Build(string vendor, string language, bool wpf, bool forms, string? languageVersion = null)
	{
		string root = ProductCopyrightTests.RepositoryRoot(), packages = Path.Combine(root, "artifacts", "nuget-packages");
		string openAvalon = Regex.Match(File.ReadAllText(Path.Combine(root, "global.json")), @"""OpenAvalon\.Sdk"": ""(.+?)""").Groups[1].Value;
		if (vendor == "OpenAvalon")
			Assert.SkipUnless(Directory.Exists(Path.Combine(packages, "openavalon.sdk", openAvalon)), "The packages of OpenAvalon are not here");
		bool isCSharp = language == "C#";
		var properties = new Dictionary<string, string> { ["RootNamespace"] = "My.App", ["UseWPF"] = wpf ? "true" : "false", ["UseWindowsForms"] = forms ? "true" : "false" };
		if (isCSharp) {
			properties["ImplicitUsings"] = languageVersion is null ? "enable" : "disable";
			properties["Nullable"] = "enable";
			if (languageVersion != null)
				properties["LangVersion"] = languageVersion;
		}
		string project = Path.Combine(directory, isCSharp ? "App.csproj" : "App.vbproj");
		File.WriteAllText(project, new XElement("Project", new XAttribute("Sdk", vendor == "Microsoft" ? "Microsoft.NET.Sdk" : "OpenAvalon.Sdk/" + openAvalon),
			new XElement("PropertyGroup", new XElement("TargetFramework", vendor == "Microsoft" ? "net11.0-windows" : "net11.0"), new XElement("OutputType", "Library"),
				new XElement("EnableWindowsTargeting", "true"), properties.Select(property => new XElement(property.Key, property.Value)))).ToString());

		string folder = Path.Combine(directory, "Views");
		using (var service = Open(properties, "Views")) {
			var templates = await service.GetInstalledTemplatesAsync(TestContext.Current.CancellationToken);
			var offered = TemplateSummary.OrderItemsFor(language, templates.Where(template => template.RequiredProperty != null), name => properties.GetValueOrDefault(name) == "true").ToArray();
			Assert.Equal((wpf ? 4 : 0) + (forms ? 2 : 0), offered.Length);
			string code = isCSharp ? ".cs" : ".vb";
			foreach (var template in offered) {
				string kind = Kind(template), name = "My" + kind;
				string[] expected = kind == "WpfResourceDictionary" ? [name + ".xaml"] : wpf && kind.StartsWith("Wpf") ? [name + ".xaml", name + ".xaml" + code] : [name + code, name + ".Designer" + code];
				Assert.Equal(expected, await Add(service, template, name, folder)); // the first one is opened
			}
		}
		foreach (string file in Directory.GetFiles(folder)) {
			string text = File.ReadAllText(file);
			Assert.DoesNotContain("#if", text);
			Assert.DoesNotContain("Company.", text);
			if (isCSharp && Path.GetExtension(file) == ".cs")
				Assert.Contains(languageVersion is null ? "namespace My.App.Views;" : "namespace My.App.Views\n{", text.ReplaceLineEndings("\n"));
		}

		await BuildProject(project);
	}

	/// <summary>Builds a project with the packages of the repository, and expects neither errors nor warnings of the compiler.</summary>
	internal static async Task BuildProject(string project)
	{
		string root = ProductCopyrightTests.RepositoryRoot(), directory = Path.GetDirectoryName(project)!;
		string dotnet = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
		var start = new ProcessStartInfo(dotnet) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
		foreach (string argument in new[] { "build", project, "-nodeReuse:false", "-v:q", "-warnaserror:MSB3270", "-p:RestoreConfigFile=" + Path.Combine(root, "NuGet.config") })
			start.ArgumentList.Add(argument);
		start.Environment["NUGET_PACKAGES"] = Path.Combine(root, "artifacts", "nuget-packages");
		foreach (string variable in new[] { "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildLoadMicrosoftTargetsReadOnly" })
			start.Environment.Remove(variable);
		using var process = Process.Start(start)!;
		var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
		var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromMinutes(3));
		try {
			await process.WaitForExitAsync(timeout.Token);
		} finally {
			if (!process.HasExited)
				process.Kill(entireProcessTree: true);
		}
		string log = await output + await error;
		Assert.True(process.ExitCode == 0, log);
		Assert.DoesNotContain("warning CS", log);
		Assert.DoesNotContain("warning BC", log);
	}
}
