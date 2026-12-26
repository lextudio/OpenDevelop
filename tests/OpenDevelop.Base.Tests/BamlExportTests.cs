using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project.Sdk;
using OpenDevelop.AssemblyProjects;
using Xunit;
using ILSpySettings = ICSharpCode.ILSpyX.Settings.DecompilerSettings;

namespace OpenDevelop.Base.Tests;

/// <summary>A WPF assembly saved as a project has its XAML again, from the Projects pad and from ILSpy's own Save Code.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class BamlExportTests : IDisposable
{
	static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
	static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
	readonly string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "od-baml-" + Guid.NewGuid().ToString("N"))).FullName;

	public BamlExportTests()
	{
		ILSpyComposition.Start();
		// The IDE knows its SDK from the start; here it is the one that runs the tests.
		DotNetSdkService.SelectedSdkRootPath = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
	}

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		Directory.Delete(directory, true);
	}

	[UITheory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TheProject_HasTheXamlAndItsCode(bool withILSpy)
	{
		// Alone in a folder, as a downloaded library is: beside the built fixture there is an implementation of WPF.
		string alone = Path.Combine(directory, "BamlFixture.dll");
		File.Copy(Fixture, alone);
		var (folder, project, errors) = await Export(alone, withILSpy);
		Assert.Empty(errors);

		string windowFile = Assert.Single(Directory.GetFiles(folder, "MainWindow.xaml", SearchOption.AllDirectories));
		XElement window = XDocument.Load(windowFile).Root!;
		Assert.Equal(Presentation + "Window", window.Name);
		Assert.Equal("BamlFixture.MainWindow", (string?)window.Attribute(X + "Class"));
		XElement text = Assert.Single(window.Descendants(Presentation + "TextBlock"));
		Assert.Equal("Greeting", (string?)(text.Attribute(X + "Name") ?? text.Attribute("Name")));
		Assert.Equal("{StaticResource AccentBrush}", (string?)text.Attribute("Foreground"));
		Assert.Equal("OnGreet", (string?)Assert.Single(window.Descendants(Presentation + "Button")).Attribute("Click"));

		// What the markup compiler writes is not in the code: it would be there twice.
		string code = File.ReadAllText(windowFile + ".cs");
		Assert.Contains("partial class MainWindow", code);
		Assert.Contains("OnGreet", code);
		Assert.DoesNotContain("void InitializeComponent", code);
		Assert.DoesNotContain("Connect(int", code);
		Assert.DoesNotContain("TextBlock Greeting;", code);

		string colors = Assert.Single(Directory.GetFiles(folder, "colors.xaml", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive }));
		XElement brush = Assert.Single(XDocument.Load(colors).Root!.Elements(Presentation + "SolidColorBrush"));
		Assert.Equal("AccentBrush", (string?)brush.Attribute(X + "Key"));

		// Without WPF's assemblies the target type is an element with a made-up name in it, and the property is Control.Margin or the like. macOS and
		// Linux have Microsoft's reference assemblies from the SDK.
		XElement style = Assert.Single(XDocument.Load(colors).Root!.Elements(Presentation + "Style"));
		Assert.Equal("{x:Type Button}", (string?)style.Attribute("TargetType"));
		Assert.Equal("Margin", (string?)Assert.Single(style.Descendants(Presentation + "Setter")).Attribute("Property"));

		Assert.Empty(Directory.GetFiles(folder, "*.baml", SearchOption.AllDirectories));
		Assert.Contains("App.xaml", Items(project, "ApplicationDefinition"));
		Assert.DoesNotContain("App.xaml", Items(project, "Page"));
	}

	[UITheory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ADamagedDocument_CostsOnlyItself(bool withILSpy)
	{
		byte[] bytes = File.ReadAllBytes(Fixture);
		// A document of BAML begins with this name; the version behind it says how to read the rest.
		byte[] signature = Encoding.Unicode.GetBytes("MSBAML");
		var starts = new List<int>();
		for (int at = bytes.AsSpan().IndexOf(signature); at >= 0;) {
			starts.Add(at);
			int next = bytes.AsSpan(at + 1).IndexOf(signature);
			at = next < 0 ? -1 : at + 1 + next;
		}
		Assert.Equal(3, starts.Count);
		bytes.AsSpan(starts[0], signature.Length).Fill(0xFF);
		string damaged = Path.Combine(directory, "BamlFixture.dll");
		File.WriteAllBytes(damaged, bytes);

		var (folder, project, errors) = await Export(damaged, withILSpy);
		if (!withILSpy) // ILSpy's own export does not tell
			Assert.Contains(".baml", Assert.Single(errors));
		Assert.Equal(2, Directory.GetFiles(folder, "*.xaml", SearchOption.AllDirectories).Length);
		Assert.Single(Directory.GetFiles(folder, "MainWindow*.cs", SearchOption.AllDirectories));
		Assert.Equal("Project", project.Root!.Name.LocalName);
	}

	[Theory]
	[InlineData(".NETCoreApp,Version=v10.0", "net10.0-windows")]
	[InlineData(".NETCoreApp,Version=v3.1", "netcoreapp3.1")]
	[InlineData(".NETFramework,Version=v4.0", "net40")]
	[InlineData(".NETFramework,Version=v4.8", "net48")]
	[InlineData(".NETFramework,Version=v4.7.2", "net472")]
	[InlineData(".NETStandard,Version=v2.0", null)]
	[InlineData(".NETFramework,Version=v2.0", null)]
	[InlineData("nonsense", null)]
	[InlineData("", null)]
	public void TheFramework_NamesAWpfProject(string id, string? expected) => Assert.Equal(expected, WpfReferences.TargetFramework(id));

	[Fact]
	public void WithoutWpf_ItsReferenceAssembliesAreFound()
	{
		using var module = new PEFile(Fixture);
		var resolver = WpfReferences.Behind(new FindsNothing(), module.DetectTargetFrameworkId());
		MetadataFile found = resolver.Resolve(AssemblyNameReference.Parse("PresentationFramework, Version=10.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35"))!;
		Assert.NotNull(found);
		Assert.Contains("microsoft.windowsdesktop.app.ref", found.FileName, StringComparison.OrdinalIgnoreCase);
		Assert.Equal(10, found.Metadata.GetAssemblyDefinition().Version.Major);
		Assert.Null(resolver.Resolve(AssemblyNameReference.Parse("Newtonsoft.Json, Version=13.0.0.0, Culture=neutral, PublicKeyToken=null")));
	}

	/// <summary>"Set Target Framework" holds for WPF as for every other reference.</summary>
	[UITheory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TheFrameworkTheUserSet_IsThatOfWpfToo(bool withILSpy)
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "WPF itself can be installed there; the SDK is not asked then.");
		// Another one in each case: what was found once is not looked for again.
		string version = withILSpy ? "8.0" : "9.0", alone = Path.Combine(directory, "BamlFixture.dll");
		File.Copy(Fixture, alone);
		Assert.DoesNotContain($"net{version}-windows", WpfReferences.Asked);
		TargetFrameworks.Select(alone, ".NETCoreApp,Version=v" + version);
		try {
			var (folder, _, errors) = await Export(alone, withILSpy);
			Assert.Empty(errors);
			Assert.Contains($"net{version}-windows", WpfReferences.Asked);
			XElement button = Assert.Single(XDocument.Load(Assert.Single(Directory.GetFiles(folder, "MainWindow.xaml", SearchOption.AllDirectories))).Descendants(Presentation + "Button"));
			Assert.Equal("OnGreet", (string?)button.Attribute("Click"));
		} finally {
			TargetFrameworks.Select(alone, null);
		}
	}

	/// <summary>As the export of the Projects pad does it: see <see cref="ProjectExportTests"/>.</summary>
	[UIFact]
	public async Task ALibraryILSpySaves_ReferencesPackages()
	{
		string file = Path.Combine(directory, "Library.dll");
		ProjectExportTests.WriteLibrary(file, ".NETStandard,Version=v2.0");
		var (_, project, _) = await Export(file, withILSpy: true);
		Assert.Contains(project.Descendants("PackageReference"), e => (string?)e.Attribute("Include") == "System.Net.Http.Json");
		Assert.DoesNotContain(project.Descendants("HintPath"), e => e.Value.Contains("Microsoft.NETCore.App"));
	}

	sealed class FindsNothing : IAssemblyResolver
	{
		public MetadataFile? Resolve(IAssemblyReference reference) => null;
		public MetadataFile? ResolveModule(MetadataFile mainModule, string moduleName) => null;
		public Task<MetadataFile?> ResolveAsync(IAssemblyReference reference) => Task.FromResult<MetadataFile?>(null);
		public Task<MetadataFile?> ResolveModuleAsync(MetadataFile mainModule, string moduleName) => Task.FromResult<MetadataFile?>(null);
		public IDisposable? BeginSnapshot() => null;
	}

	async Task<(string Folder, XDocument Project, IReadOnlyList<string> Errors)> Export(string assembly, bool withILSpy)
	{
		if (!withILSpy) {
			var result = await ProjectExport.SaveAsync(assembly, Path.Combine(directory, "saved"), new DecompilerSettings { ThrowOnAssemblyResolveErrors = false }, ["Decompiled"],
				null, TestContext.Current.CancellationToken);
			return (Path.GetDirectoryName(result.ProjectFile)!, XDocument.Load(result.ProjectFile), result.Errors);
		}
		string folder = Directory.CreateDirectory(Path.Combine(directory, "ilspy")).FullName;
		var settings = App.ExportProvider.GetExportedValue<SettingsService>();
		var loaded = settings.AssemblyListManager.CreateList("baml tests").OpenAssembly(assembly);
		loaded.TargetFrameworkIdOverride = TargetFrameworks.Selected(assembly);
		await loaded.GetLoadResultAsync();
		var options = new DecompilationOptions(new ICSharpCode.ILSpyX.LanguageVersion("Latest"), new ILSpySettings { ThrowOnAssemblyResolveErrors = false }, settings.DisplaySettings) {
			FullDecompilation = true, SaveAsProjectDirectory = folder, CancellationToken = TestContext.Current.CancellationToken
		};
		var output = new PlainTextOutput();
		new CSharpLanguage().DecompileAssembly(loaded, output, options);
		return (folder, XDocument.Parse(output.ToString()), []);
	}

	static IEnumerable<string?> Items(XDocument project, string type) => project.Descendants().Where(e => e.Name.LocalName == type)
		.Select(e => Path.GetFileName(((string?)e.Attribute("Include") ?? (string?)e.Attribute("Update"))?.Replace('\\', '/')));

	static string Fixture {
		get {
			string? root = AppContext.BaseDirectory;
			while (!Directory.Exists(Path.Combine(root, "tests", "fixtures", "BamlFixture")))
				root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("tests/fixtures/BamlFixture");
			string configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
			return Path.Combine(root, "tests", "fixtures", "BamlFixture", "bin", configuration, "net10.0-windows", "BamlFixture.dll");
		}
	}
}
