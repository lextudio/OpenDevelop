using System;
using System.Collections.Generic;
using System.Xml.Linq;
using OpenDevelop.Extensibility.Build;
using OpenDevelop.Extensibility.Designers;
using Xunit;

namespace OpenDevelop.Base.Tests;

// DesignerClaim decides, from a document's text alone, which declared designer opens it; it travels through the manifest
// in its Serialize form. These cover the claims the ported designers declare (GTK, MewUI, Workflow, MAUI, WPF) and the
// manifest form's escaping, then the DisplayBinding codon the generator writes for a Designer.
// See doc/technotes/designer-extensibility.md.
public class DesignerClaimTests
{
	const string MauiNamespace = "http://schemas.microsoft.com/dotnet/2021/maui";
	const string MauiClrNamespace = "clr-namespace:Microsoft.Maui.Controls;assembly=Microsoft.Maui.Controls";
	const string ActivitiesNamespace = "http://schemas.microsoft.com/netfx/2009/xaml/activities";

	static readonly DesignerClaim Gtk4 = DesignerClaim.XmlRoot("interface").WithChild("requires", ("lib", "gtk"), ("version", "4*"));
	static readonly DesignerClaim MewUI = DesignerClaim.XmlRoot("Window").WithAttribute("Class", "?*");
	static readonly DesignerClaim Workflow = DesignerClaim.XmlRoot("Activity").InNamespace(ActivitiesNamespace);
	static readonly DesignerClaim Maui = DesignerClaim.AnyXmlRoot().InNamespace(MauiNamespace, MauiClrNamespace);
	static readonly DesignerClaim Wpf = DesignerClaim.AnyXmlRoot().ExceptRoots("ResourceDictionary", "Application", "Activity").OrMalformed();

	/// <summary>Every claim above, and the same claim after a trip through the manifest form.</summary>
	public static IEnumerable<object[]> Claims()
	{
		foreach (var claim in new[] { Gtk4, MewUI, Workflow, Maui, Wpf }) {
			yield return new object[] { claim.Serialize(), false };
			yield return new object[] { claim.Serialize(), true };
		}
	}

	static DesignerClaim Read(string serialized, bool roundTrip)
	{
		var claim = DesignerClaim.Parse(serialized);
		return roundTrip ? DesignerClaim.Parse(claim.Serialize()) : claim;
	}

	[Fact]
	public void Gtk4_NeedsAnInterfaceThatRequiresGtk4()
	{
		Assert.True(Gtk4.Matches("<interface><requires lib=\"gtk\" version=\"4.12\"/><object class=\"GtkWindow\"/></interface>"));
		Assert.False(Gtk4.Matches("<interface><requires lib=\"gtk+\" version=\"3.24\"/></interface>"));
		Assert.False(Gtk4.Matches("<interface><requires lib=\"gtk\" version=\"3.0\"/></interface>"));
		Assert.False(Gtk4.Matches("<interface/>"));
		Assert.False(Gtk4.Matches("<template><requires lib=\"gtk\" version=\"4.0\"/></template>"));
	}

	[Fact]
	public void MewUI_NeedsAWindowThatNamesItsClass()
	{
		Assert.True(MewUI.Matches("<Window xmlns=\"http://schemas.lextudio.com/mewui/2026\" Class=\"Sample.MainWindow\"/>"));
		// '?*' is "not empty": one character or more.
		Assert.True(MewUI.Matches("<Window Class=\"A\"/>"));
		Assert.False(MewUI.Matches("<Window Class=\"\"/>"));
		Assert.False(MewUI.Matches("<Window Title=\"No class\"/>"));
		Assert.False(MewUI.Matches("<Page Class=\"A\"/>"));
	}

	[Fact]
	public void Workflow_NeedsAnActivityInTheActivitiesNamespace()
	{
		Assert.True(Workflow.Matches($"<Activity xmlns=\"{ActivitiesNamespace}\" x:Class=\"Flow\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"/>"));
		Assert.False(Workflow.Matches("<Activity xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>"));
		Assert.False(Workflow.Matches("<Activity/>"));
		Assert.False(Workflow.Matches($"<Sequence xmlns=\"{ActivitiesNamespace}\"/>"));
	}

	[Theory]
	[InlineData("ContentPage", MauiNamespace, true)]
	[InlineData("Shell", MauiNamespace, true)]
	[InlineData("Application", MauiClrNamespace, true)]
	[InlineData("ContentPage", "http://schemas.microsoft.com/winfx/2006/xaml/presentation", false)]
	[InlineData("ContentPage", "", false)]
	public void Maui_TakesAnyRootInEitherNamespace(string root, string ns, bool expected)
	{
		string text = ns.Length == 0 ? $"<{root}/>" : $"<{root} xmlns=\"{ns}\"/>";
		Assert.Equal(expected, Maui.Matches(text));
		Assert.Equal(expected, DesignerClaim.Parse(Maui.Serialize()).Matches(text));
	}

	[Theory]
	[InlineData("<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>", true)]
	[InlineData("<UserControl/>", true)]
	[InlineData("<ResourceDictionary/>", false)]
	[InlineData("<Application/>", false)]
	[InlineData("<Activity/>", false)]
	// Not well-formed, or empty: the WPF designer still opens it, to show the error.
	[InlineData("<Window><Grid></Window>", true)]
	[InlineData("", true)]
	[InlineData("   ", true)]
	public void Wpf_TakesAnyRootButThreeAndMalformedText(string text, bool expected)
	{
		Assert.Equal(expected, Wpf.Matches(text));
		Assert.Equal(expected, DesignerClaim.Parse(Wpf.Serialize()).Matches(text));
	}

	[Fact]
	public void WithoutOrMalformed_TextThatIsNotXmlNeverMatches()
	{
		var anyRoot = DesignerClaim.AnyXmlRoot();
		Assert.True(anyRoot.Matches("<a/>"));
		Assert.False(anyRoot.Matches("<a>"));
		Assert.False(anyRoot.Matches(""));
		Assert.False(anyRoot.Matches(null));
		Assert.False(anyRoot.MatchesMalformed);
	}

	[Theory]
	[MemberData(nameof(Claims))]
	public void Serialize_IsStableThroughParse(string serialized, bool roundTrip)
	{
		var claim = Read(serialized, roundTrip);
		Assert.Equal(serialized, claim.Serialize());
	}

	[Fact]
	public void Serialize_WritesTheDocumentedForm()
	{
		Assert.Equal("root=interface;child=requires|lib=gtk|version=4*", Gtk4.Serialize());
		Assert.Equal("root=Window;attr=Class|?*", MewUI.Serialize());
		Assert.Equal("root=Activity;ns=" + ActivitiesNamespace, Workflow.Serialize());
		Assert.Equal("root=*;notroot=ResourceDictionary|Application|Activity;malformed=yes", Wpf.Serialize());
	}

	[Fact]
	public void Namespaces_EscapeTheManifestSeparators()
	{
		string serialized = Maui.Serialize();
		// The CLR namespace's ';' and '=' would split the claim; they and '%' are percent-encoded.
		Assert.Equal("root=*;ns=" + MauiNamespace + "|clr-namespace:Microsoft.Maui.Controls%3Bassembly%3DMicrosoft.Maui.Controls", serialized);
		var parsed = DesignerClaim.Parse(serialized);
		Assert.Equal(new[] { MauiNamespace, MauiClrNamespace }, parsed.RootNamespaces);

		var odd = DesignerClaim.AnyXmlRoot().InNamespace("urn:a%20b|c=d;e");
		Assert.Equal("root=*;ns=urn:a%2520b%7Cc%3Dd%3Be", odd.Serialize());
		Assert.Equal(new[] { "urn:a%20b|c=d;e" }, DesignerClaim.Parse(odd.Serialize()).RootNamespaces);
		Assert.True(DesignerClaim.Parse(odd.Serialize()).Matches("<x xmlns=\"urn:a%20b|c=d;e\"/>"));
	}

	[Fact]
	public void Builders_KeepWhatTheyCopy()
	{
		// Each builder returns a copy: the original is unchanged, and the copy keeps the exclusions and the malformed rule.
		var claim = DesignerClaim.AnyXmlRoot().ExceptRoots("A").OrMalformed().InNamespace("urn:x").WithAttribute("Class").WithChild("c");
		Assert.Equal(new[] { "A" }, claim.ExcludedRoots);
		Assert.True(claim.MatchesMalformed);
		Assert.Equal(new[] { "urn:x" }, claim.RootNamespaces);
		Assert.Empty(Wpf.RootNamespaces);
		Assert.True(claim.Matches("<B xmlns=\"urn:x\" Class=\"k\"><c/></B>"));
		Assert.False(claim.Matches("<A xmlns=\"urn:x\" Class=\"k\"><c/></A>"));
		Assert.False(claim.Matches("<B xmlns=\"urn:x\"><c/></B>"));
		Assert.False(claim.Matches("<B xmlns=\"urn:x\" Class=\"k\"/>"));
	}

	[Fact]
	public void Glob_MatchesStarAndQuestionMarkLiterallyOtherwise()
	{
		var claim = DesignerClaim.XmlRoot("r").WithAttribute("v", "a?c*.x");
		Assert.True(claim.Matches("<r v=\"abc.x\"/>"));
		Assert.True(claim.Matches("<r v=\"a.cdef.x\"/>"));
		Assert.False(claim.Matches("<r v=\"ac.x\"/>"));
		// '.' is a literal dot, not "any character".
		Assert.False(claim.Matches("<r v=\"abcdefx\"/>"));
		// A value spanning lines still matches '*'.
		Assert.True(claim.Matches("<r v=\"abc&#10;.x\"/>"));
	}

	[Theory]
	[InlineData("")]
	[InlineData("ns=urn:x")]
	[InlineData("root=a;bogus=1")]
	[InlineData("root=a;attr=noPattern")]
	[InlineData("root=a;child=c|noEquals")]
	[InlineData("root")]
	[InlineData("root=not a name")]
	public void Parse_RefusesMalformedClaims(string text)
	{
		Assert.ThrowsAny<Exception>(() => DesignerClaim.Parse(text));
	}

	[Fact]
	public void InNamespace_TakesAllNamespacesAtOnce()
	{
		Assert.Throws<InvalidOperationException>(() => Workflow.InNamespace("urn:other"));
		Assert.Throws<ArgumentException>(() => DesignerClaim.AnyXmlRoot().InNamespace(" "));
		Assert.Throws<ArgumentException>(() => DesignerClaim.XmlRoot("r").WithAttribute("v", "a;b"));
		Assert.Throws<ArgumentException>(() => DesignerClaim.AnyXmlRoot().ExceptRoots("not a name"));
	}

	[Fact]
	public void Designer_RefusesSeparatorsInWhatTheManifestJoins()
	{
		Assert.Throws<ArgumentException>(() => new Designer("d", "Design", ".x") { XamlDialects = new[] { "A,B" } });
		Assert.Throws<ArgumentException>(() => new Designer("d", "Design", ".x") { XamlDialects = Array.Empty<string>() });
		Assert.Throws<ArgumentException>(() => DesignerHost.Bundled("Host/a;b.dll"));
		Assert.Throws<ArgumentException>(() => DesignerHost.Bundled("../Host/a.dll"));
		Assert.Throws<ArgumentException>(() => DesignerHost.Bundled("Host/a.dll").WithPoolKey("a|b"));
		// A native host is a program, whose .exe the IDE adds; a .NET host is a .dll.
		Assert.Throws<ArgumentException>(() => DesignerHost.Executable("Host/a.dll"));
		Assert.Throws<ArgumentException>(() => DesignerHost.Executable("Host/a.exe"));
		Assert.Throws<ArgumentException>(() => DesignerHost.Executable("../a"));
		Assert.Throws<ArgumentException>(() => DesignerHost.Bundled("Host/a"));
		Assert.Equal("Host/a.b", DesignerHost.Executable("Host/a.b").Path);
	}

	[Fact]
	public void DesignerBinding_WritesAPlainDesignerForTheGenericView()
	{
		var designer = new Designer("Sample.Gtk", "Design", ".ui", ".blp") {
			Claim = Gtk4,
			Host = DesignerHost.Bundled("Host/Sample.Host.dll").WithPoolKey("gtk4"),
		};
		XElement binding = AddInManifestGenerator.DesignerBinding(designer, inProcess: false);
		Assert.Equal(AddInManifestGenerator.DesignerBindingClass, (string?)binding.Attribute("class"));
		Assert.Equal(@"\.(ui|blp)$", (string?)binding.Attribute("fileNamePattern"));
		Assert.Equal("Host/Sample.Host.dll", (string?)binding.Attribute("designerHost"));
		Assert.Equal("Bundled", (string?)binding.Attribute("designerRuntime"));
		Assert.Equal("gtk4", (string?)binding.Attribute("designerPoolKey"));
		Assert.Equal(Gtk4.Serialize(), (string?)binding.Attribute("designerClaim"));
		Assert.Null(binding.Attribute("designerXamlDialects"));
		Assert.Null(binding.Attribute("designerView"));
	}

	[Fact]
	public void DesignerBinding_WritesADialectDesignerWithItsHostsAndView()
	{
		var designer = new Designer("Sample.Xaml", "Design", ".xaml") {
			XamlDialects = new[] { "WinUI", "Uno" },
			Host = DesignerHost.Bundled("SurfaceHost/Child.dll"),
			DialectHosts = new Dictionary<string, DesignerHost> {
				["Uno"] = DesignerHost.ProjectRuntime("UnoHost/Uno.dll").WithPoolKey("uno"),
				["WinUI"] = DesignerHost.Bundled("WinUIHost/W.dll"),
			},
			View = typeof(DesignerClaimTests),
		};
		XElement binding = AddInManifestGenerator.DesignerBinding(designer, inProcess: true);
		Assert.Equal(AddInManifestGenerator.XamlDesignerBindingClass, (string?)binding.Attribute("class"));
		Assert.Equal("WinUI,Uno", (string?)binding.Attribute("designerXamlDialects"));
		// A dialect host without a pool key gets the designer's id and its dialect; the designer's own host, the id.
		Assert.Equal("Uno=ProjectRuntime|UnoHost/Uno.dll|uno;WinUI=Bundled|WinUIHost/W.dll|Sample.Xaml.WinUI", (string?)binding.Attribute("designerDialectHosts"));
		Assert.Equal("Sample.Xaml", (string?)binding.Attribute("designerPoolKey"));
		Assert.Equal(typeof(DesignerClaimTests).FullName, (string?)binding.Attribute("designerView"));
		Assert.Null(binding.Attribute("designerClaim"));
	}

	[Fact]
	public void DesignerBinding_RefusesWhatTheIdeCouldNotRun()
	{
		var withView = new Designer("Sample.View", "Design", ".x") { Host = DesignerHost.Bundled("Host/H.dll"), View = typeof(object) };
		Assert.Throws<InvalidOperationException>(() => AddInManifestGenerator.DesignerBinding(withView, inProcess: false));

		var strayHost = new Designer("Sample.Stray", "Design", ".xaml") {
			XamlDialects = new[] { "WinUI" },
			Host = DesignerHost.Bundled("Host/H.dll"),
			DialectHosts = new Dictionary<string, DesignerHost> { ["Uno"] = DesignerHost.Bundled("Host/U.dll") },
		};
		Assert.Throws<InvalidOperationException>(() => AddInManifestGenerator.DesignerBinding(strayHost, inProcess: true));

		var noHost = new Designer("Sample.NoHost", "Design", ".x");
		Assert.Throws<InvalidOperationException>(() => AddInManifestGenerator.DesignerBinding(noHost, inProcess: true));
	}
}
