using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.SharpDevelop.LanguageServices.Xaml;
using OpenDevelop.Extensibility.Build;
using OpenDevelop.Extensibility.Designers;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The design canvas's side of a declared designer: ContributedDesignerDescriptor reads the DisplayBinding codon the
// manifest generator writes (AddInManifestGenerator.DesignerBinding, so each case starts from the generator's own
// output), picks a dialect's host (ForDialect, ResolveLaunch) and the host file (HostDll), and tests files on disk for
// a dialect registered from a claim (MatchesFile). See doc/technotes/designer-extensibility.md.
public sealed class ContributedDesignerDescriptorTests : IDisposable
{
	readonly string directory = Path.Combine(Path.GetTempPath(), "od-designer-" + Guid.NewGuid().ToString("N"));
	readonly List<string> registeredDialects = new();

	public ContributedDesignerDescriptorTests() => Directory.CreateDirectory(directory);

	public void Dispose()
	{
		foreach (string dialect in registeredDialects)
			XamlDialectRegistry.Unregister(dialect);
		try {
			Directory.Delete(directory, recursive: true);
		} catch (IOException) {
		}
	}

	/// <summary>A codon of an add-in whose manifest is <c>directory/Test.addin</c> and whose runtime is this test
	/// assembly, with the attributes the generator wrote for <paramref name="designer"/>.</summary>
	Codon CodonFor(Designer designer, bool inProcess = true)
		=> Codon(AddInManifestGenerator.DesignerBinding(designer, inProcess));

	Codon Codon(XElement binding)
	{
		var addIn = AddIn.Load(new AddInTreeImpl(null), new StringReader(
			"<AddIn name='T'><Manifest><Identity name='Test.Designer'/></Manifest>"
			+ $"<Runtime><Import assembly=':{typeof(ContributedDesignerDescriptorTests).Assembly.GetName().Name}'/></Runtime></AddIn>"));
		addIn.FileName = Path.Combine(directory, "Test.addin");
		var properties = new Properties();
		foreach (XAttribute attribute in binding.Attributes())
			properties.Set(attribute.Name.LocalName, attribute.Value);
		return new Codon(addIn, binding.Name.LocalName, properties, null);
	}

	static Designer WinUILike(DesignerClaim? claim = null) => new("Test.WinUI", "Design", ".xaml") {
		Claim = claim,
		XamlDialects = new[] { "TestWinUI", "TestUno" },
		Host = DesignerHost.Bundled("SurfaceHost/Surface.Child.dll").WithPoolKey("surface"),
		DialectHosts = new Dictionary<string, DesignerHost> {
			["TestUno"] = DesignerHost.ProjectRuntime("UnoHost/Uno.Host.dll").WithPoolKey("uno"),
		},
		View = typeof(ContributedDesignerDescriptorTests),
	};

	string Touch(string relativePath, string text = "")
	{
		string path = Path.Combine(directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
		return path;
	}

	void Register(string dialect, Func<string, bool> matches)
	{
		XamlDialectRegistry.Register(new XamlDialectRegistration(dialect, matches));
		registeredDialects.Add(dialect);
	}

	[Fact]
	public void FromCodon_ReadsWhatTheGeneratorWrote()
	{
		var claim = DesignerClaim.AnyXmlRoot().InNamespace("urn:a", "clr-namespace:B;assembly=C").ExceptRoots("X").OrMalformed();
		var descriptor = ContributedDesignerDescriptor.FromCodon(CodonFor(WinUILike(claim)));

		Assert.Equal("Test.WinUI", descriptor.Id);
		Assert.Equal("Design", descriptor.Title);
		Assert.Equal(directory, descriptor.AddInDirectory);
		Assert.Equal("SurfaceHost/Surface.Child.dll", descriptor.HostPath);
		Assert.Equal(DesignerHostRuntime.Bundled, descriptor.Runtime);
		Assert.Equal("surface", descriptor.PoolKey);
		Assert.Equal(claim.Serialize(), descriptor.Claim!.Serialize());
		Assert.Equal(new[] { "TestWinUI", "TestUno" }, descriptor.XamlDialects);
		Assert.Equal(@"\.(xaml)$", descriptor.FileNamePattern);
		Assert.Equal(typeof(ContributedDesignerDescriptorTests), descriptor.ViewType);
		var uno = Assert.Single(descriptor.DialectHosts);
		Assert.Equal("TestUno", uno.Key);
		Assert.Equal((DesignerHostRuntime.ProjectRuntime, "UnoHost/Uno.Host.dll", "uno"), uno.Value);
		// A designer that declares neither gets neither, and nothing is created to find that out.
		Assert.Null(descriptor.CreateCodeBehind());
		Assert.Null(descriptor.HostLauncher.Value);
	}

	[Fact]
	public void FromCodon_FillsTheDefaultsOfAPlainDesigner()
	{
		var plain = new Designer("Test.Plain", "Design", ".ui") { Host = DesignerHost.Bundled("Host/Plain.dll") };
		XElement binding = AddInManifestGenerator.DesignerBinding(plain, inProcess: false);
		binding.SetAttributeValue("title", "");
		var descriptor = ContributedDesignerDescriptor.FromCodon(Codon(binding));

		Assert.Equal("Design", descriptor.Title);
		Assert.Equal("Test.Plain", descriptor.PoolKey);
		Assert.Null(descriptor.Claim);
		Assert.Empty(descriptor.XamlDialects);
		Assert.Empty(descriptor.DialectHosts);
		Assert.Null(descriptor.ViewType);
	}

	[Theory]
	[InlineData("designerHost", "")]
	[InlineData("designerRuntime", "Somewhere")]
	[InlineData("designerDialectHosts", "TestUno")]
	[InlineData("designerDialectHosts", "TestUno=Bundled|only-two")]
	[InlineData("designerDialectHosts", "TestUno=Elsewhere|Host/U.dll|u")]
	public void FromCodon_RefusesAMalformedCodon(string attribute, string value)
	{
		XElement binding = AddInManifestGenerator.DesignerBinding(WinUILike(), inProcess: true);
		binding.SetAttributeValue(attribute, value);
		Assert.Throws<InvalidOperationException>(() => ContributedDesignerDescriptor.FromCodon(Codon(binding)));
	}

	[Fact]
	public void ForDialect_SwapsOnlyTheHost()
	{
		var descriptor = ContributedDesignerDescriptor.FromCodon(CodonFor(WinUILike(DesignerClaim.XmlRoot("Page"))));

		var uno = descriptor.ForDialect("testuno");
		Assert.NotSame(descriptor, uno);
		Assert.Equal(("UnoHost/Uno.Host.dll", DesignerHostRuntime.ProjectRuntime, "uno"), (uno.HostPath, uno.Runtime, uno.PoolKey));
		Assert.Equal((descriptor.Id, descriptor.Title, descriptor.AddInDirectory), (uno.Id, uno.Title, uno.AddInDirectory));
		Assert.Same(descriptor.Claim, uno.Claim);
		Assert.Same(descriptor.XamlDialects, uno.XamlDialects);
		Assert.Equal(descriptor.FileNamePattern, uno.FileNamePattern);
		Assert.Equal(descriptor.ViewType, uno.ViewType);
		Assert.Same(descriptor.HostLauncher, uno.HostLauncher);
		Assert.Same(descriptor.CreateCodeBehind, uno.CreateCodeBehind);

		// A dialect without a host of its own, or none at all, keeps the declared host.
		Assert.Same(descriptor, descriptor.ForDialect("TestWinUI"));
		Assert.Same(descriptor, descriptor.ForDialect("Unknown"));
		Assert.Same(descriptor, descriptor.ForDialect(null));
	}

	[Fact]
	public void ResolveLaunch_StartsTheHostOfTheFilesDialect()
	{
		var designer = new Designer("Test.Dialects", "Design", ".xaml") {
			XamlDialects = new[] { "TestDialectA", "TestDialectB" },
			Host = DesignerHost.Bundled("HostA/A.dll").WithPoolKey("a"),
			DialectHosts = new Dictionary<string, DesignerHost> { ["TestDialectB"] = DesignerHost.Bundled("HostB/B.dll") },
		};
		var descriptor = ContributedDesignerDescriptor.FromCodon(CodonFor(designer));
		string a = Touch("a.xaml"), b = Touch("b.xaml");
		Register("TestDialectA", file => string.Equals(file, a, StringComparison.OrdinalIgnoreCase));
		Register("TestDialectB", file => string.Equals(file, b, StringComparison.OrdinalIgnoreCase));

		var launchA = descriptor.ResolveLaunch(FileName.Create(a));
		Assert.Equal(Path.Combine(directory, "HostA", "A.dll"), launchA.HostDll);
		Assert.Equal("a", launchA.PoolKey);
		Assert.Null(launchA.RuntimeConfigPath);

		var launchB = descriptor.ResolveLaunch(FileName.Create(b));
		Assert.Equal(Path.Combine(directory, "HostB", "B.dll"), launchB.HostDll);
		Assert.Equal("Test.Dialects.TestDialectB", launchB.PoolKey);
		Assert.Equal("Test.Dialects", launchB.DesignerId);
	}

	[Fact]
	public void HostDll_PrefersTheBuildForThisMachine()
	{
		var designer = new Designer("Test.Rid", "Design", ".x") {
			Host = DesignerHost.Bundled("Host/H.dll"),
		};
		var bundled = ContributedDesignerDescriptor.FromCodon(CodonFor(designer));
		string declared = Path.Combine(directory, "Host", "H.dll");
		Assert.Equal(declared, bundled.HostDll);

		string perRid = Touch($"Host/{RuntimeInformation.RuntimeIdentifier}/H.dll");
		Assert.Equal(perRid, bundled.HostDll);

		// A project-runtime host runs on the project's graph: a per-platform build is not its choice to make.
		var projectRuntime = new ContributedDesignerDescriptor("Test.Rid", "Design", directory, "Host/H.dll", DesignerHostRuntime.ProjectRuntime, "p", null);
		Assert.Equal(declared, projectRuntime.HostDll);
	}

	// The .NET of a Linux distribution names the distribution; a host is built for the portable identifier.
	[Theory]
	[InlineData("ubuntu.26.04-arm64", "linux-arm64")]
	[InlineData("rhel.10-x64", "linux-x64")]
	[InlineData("alpine.3.22-x64", "linux-musl-x64")]
	[InlineData("linux-musl-arm64", "linux-musl-arm64")]
	[InlineData("linux-x64", "linux-x64")]
	[InlineData("osx.15-arm64", "osx-arm64")]
	[InlineData("win10-x64", "win-x64")]
	public void HostFile_FindsThePortableBuild(string identifier, string portable)
	{
		string declared = Path.Combine(directory, "Host", "H");
		Touch("Host/other-arm64/H");
		Assert.Equal(declared, ContributedDesignerDescriptor.HostFile(declared, identifier));

		string portableBuild = Touch($"Host/{portable}/H");
		Assert.Equal(portableBuild, ContributedDesignerDescriptor.HostFile(declared, identifier));

		// A build for this very system goes first.
		string exactBuild = Touch($"Host/{identifier}/H");
		Assert.Equal(exactBuild, ContributedDesignerDescriptor.HostFile(declared, identifier));
	}

	[Fact]
	public void ANativeHostIsAProgramOfThisPlatform()
	{
		var descriptor = ContributedDesignerDescriptor.FromCodon(CodonFor(new Designer("Test.Native", "Design", ".lfm") { Host = DesignerHost.Executable("Host/Native.Host") }));
		string program = OperatingSystem.IsWindows() ? "Native.Host.exe" : "Native.Host";
		Assert.Equal(DesignerHostRuntime.Executable, descriptor.Runtime);
		Assert.Equal(Path.Combine(directory, "Host", program), descriptor.HostDll);
		string perRid = Touch($"Host/{RuntimeInformation.RuntimeIdentifier}/{program}");

		var launch = descriptor.ResolveLaunch(FileName.Create(Touch("unit1.lfm")));
		Assert.True(launch.IsExecutable);
		Assert.Equal(perRid, launch.HostDll);
		Assert.Null(launch.RuntimeConfigPath);
	}

	[Fact]
	public void MatchesFile_TestsTheFileOnDiskByNameAndClaim()
	{
		var designer = new Designer("Test.Flow", "Design", ".xaml") {
			Claim = DesignerClaim.XmlRoot("Activity").InNamespace("urn:flow"),
			XamlDialects = new[] { "TestFlow" },
			Host = DesignerHost.Bundled("Host/F.dll"),
		};
		var descriptor = ContributedDesignerDescriptor.FromCodon(CodonFor(designer));

		Assert.True(descriptor.MatchesFile(Touch("Flow.xaml", "<Activity xmlns='urn:flow'/>")));
		Assert.True(descriptor.MatchesFile(Touch("Upper.XAML", "<Activity xmlns='urn:flow'/>")));
		Assert.False(descriptor.MatchesFile(Touch("Page.xaml", "<Page xmlns='urn:flow'/>")));
		Assert.False(descriptor.MatchesFile(Touch("Flow.txt", "<Activity xmlns='urn:flow'/>")));
		Assert.False(descriptor.MatchesFile(Path.Combine(directory, "missing.xaml")));
		Assert.False(descriptor.MatchesFile(""));

		// Without a claim there is nothing to register a dialect from.
		var noClaim = ContributedDesignerDescriptor.FromCodon(CodonFor(WinUILike()));
		Assert.False(noClaim.MatchesFile(Touch("Any.xaml", "<Page/>")));
	}

	[Fact]
	public void XamlBinding_DeclaresItsDialectsAndReattachesWithoutAClaim()
	{
		var claimless = new ContributedXamlDesignerDisplayBinding();
		claimless.Configure(CodonFor(WinUILike()));
		Assert.Equal(new[] { "TestWinUI", "TestUno" }, claimless.Dialects);
		// Its files are decided by the dialects' registrations, which may need the project: ask again once it is loaded.
		Assert.True(claimless.ReattachWhenParserServiceIsReady);

		var claimed = new ContributedXamlDesignerDisplayBinding();
		claimed.Configure(CodonFor(WinUILike(DesignerClaim.XmlRoot("Page"))));
		Assert.False(claimed.ReattachWhenParserServiceIsReady);

		var unconfigured = new ContributedXamlDesignerDisplayBinding();
		Assert.Empty(unconfigured.Dialects);
		Assert.False(unconfigured.ReattachWhenParserServiceIsReady);
	}

	/// <summary>Claims the texts that mention a form.</summary>
	public sealed class FormsClaim : DesignerClaimTest
	{
		public override bool Matches(ICSharpCode.Core.FileName fileName, string text) => text.Contains("Form", StringComparison.Ordinal);
	}

	[Fact]
	public void ClaimTest_IsTheExtensionsOwnAndAsksAgainOnceTheProjectsAreLoaded()
	{
		var designer = new Designer("Test.Forms", "Design", ".cs") { ClaimTest = typeof(FormsClaim), Host = DesignerHost.Bundled("Host/Forms.dll") };
		var binding = new ContributedDesignerDisplayBinding();
		binding.Configure(CodonFor(designer));
		Assert.IsType<FormsClaim>(binding.Descriptor!.ClaimTest!.Value);
		Assert.True(binding.ReattachWhenParserServiceIsReady);

		// It runs in the IDE, and replaces the declarative claim.
		Assert.Throws<InvalidOperationException>(() => CodonFor(designer, inProcess: false));
		Assert.Throws<InvalidOperationException>(() => CodonFor(new Designer("Test.Both", "Design", ".cs") {
			Claim = DesignerClaim.XmlRoot("a"), ClaimTest = typeof(FormsClaim), Host = DesignerHost.Bundled("Host/Forms.dll"),
		}));
	}

	[Fact]
	public void CreateView_UsesTheExtensionsConstructor()
	{
		// typeof(ContributedDesignerDescriptorTests) has no constructor taking an OpenedFile or an IViewContent.
		var descriptor = ContributedDesignerDescriptor.FromCodon(CodonFor(WinUILike()));
		Assert.Throws<InvalidOperationException>(() => descriptor.CreateView(null!));
	}
}
