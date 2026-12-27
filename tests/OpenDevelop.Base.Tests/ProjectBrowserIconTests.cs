using System;
using System.Linq;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The icons of projects and source files in the Projects pad say their language.</summary>
public sealed class ProjectBrowserIconTests
{
	[Theory]
	[InlineData("App.csproj", "Icons.16x16.NewProjectIcon")]
	[InlineData("App.vbproj", "Icons.16x16.VBProjectNode")]
	[InlineData("App.VBPROJ", "Icons.16x16.VBProjectNode")]
	[InlineData("App.fsproj", "Icons.16x16.FSProjectNode")]
	[InlineData("App.vcxproj", "Icons.16x16.CPPProjectNode")]
	public void AProjectShowsItsOwnLanguage(string file, string icon)
	{
		Assert.Equal(icon, ProjectBrowserIconService.GetProjectIconKey(file));
		Assert.Equal(icon, ProjectBrowserIconService.GetFileIconKey(file));
		AssertIsInTheLibrary(icon);
	}

	[Theory]
	[InlineData("Index.vbhtml", "Icons.16x16.VBRazorFile")]
	[InlineData("Api.fsi", "Icons.16x16.FSSignatureFile")]
	[InlineData("build.fsx", "Icons.16x16.FSScript")]
	public void AFileShowsItsOwnLanguage(string file, string icon)
	{
		Assert.Equal(icon, ProjectBrowserIconService.GetFileIconKey(file));
		AssertIsInTheLibrary(icon);
	}

	[Fact]
	public void WhatIsNotInTheProjectLooksDifferent()
	{
		Assert.Equal("Icons.16x16.CSSourceFile", Icon("A.cs", false, ProjectBrowserNodeKind.File));
		Assert.Equal("Icons.16x16.HiddenFile", Icon("A.cs", false, ProjectBrowserNodeKind.GhostFile));
		Assert.Equal("Icons.16x16.HiddenFolderClosed", Icon("bin", true, ProjectBrowserNodeKind.GhostFolder));
		AssertIsInTheLibrary("Icons.16x16.HiddenFile");
		AssertIsInTheLibrary("Icons.16x16.HiddenFolderClosed");

		static string Icon(string name, bool isDirectory, ProjectBrowserNodeKind kind) =>
			ProjectBrowserIconService.GetIconKey(new ProjectBrowserNodeModel(name, "/app/" + name, isDirectory, kind));
	}

	[Theory]
	[InlineData("CS")]
	[InlineData("VB")]
	[InlineData("FS")]
	public void TheIconsOfTheNewProjectDialogExistForEachLanguage(string language)
	{
		foreach (var kind in new[] { "Application", "ClassLibrary", "Console" })
			AssertIsInTheLibrary("Icons.16x16." + language + kind);
	}

	static void AssertIsInTheLibrary(string icon)
	{
		if (icon == "Icons.16x16.NewProjectIcon")
			return; // an alias
		var name = icon.Split('.').Last();
		using var stream = typeof(PresentationResourceService).Assembly.GetManifestResourceStream("ICSharpCode.Core.Presentation.g.resources");
		using var reader = new System.Resources.ResourceReader(stream!);
		var path = ("Resources/VS2026/" + name + "/" + name + "_16x.xaml").ToLowerInvariant();
		Assert.Contains(path, reader.Cast<System.Collections.DictionaryEntry>().Select(entry => (string)entry.Key), StringComparer.OrdinalIgnoreCase);
	}
}
