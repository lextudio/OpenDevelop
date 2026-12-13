using System;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class XamlWinUiFallbackTests
{
	static readonly string Root = Path.Combine(Path.GetTempPath(), "od-solution");

	static string At(params string[] parts) => Path.Combine(parts.Prepend(Root).ToArray());

	[Fact]
	public void WinUiReadsBothFilesItsXamlCompilerWrites()
	{
		var files = LanguageServiceProjectSnapshotFactory.XamlGeneratedFileNames(Root, "obj", "C#", new[] { "Views/Page.xaml" }, winUI: true);

		Assert.Equal(new[] { At("obj", "Views", "Page.g.cs"), At("obj", "Views", "Page.g.i.cs") }, files);
	}

	[Fact]
	public void ABuiltProjectOfTheSolutionIsReferredToAsSource()
	{
		string app = At("App", "App.csproj"), library = At("Lib", "Lib.csproj"), indirect = At("Core", "Core.csproj");
		string package = Path.Combine(Path.GetTempPath(), "packages", "Lib.dll");

		var (references, projects) = LanguageServiceProjectSnapshotFactory.ReferSourceProjects(app,
			new[] { At("Lib", "bin", "Lib.dll"), At("Core", "bin", "Core.dll"), package },
			new[] { library },
			new[] { (library, "Lib", (string?)null), (indirect, "Core", null) });

		Assert.Equal(new[] { package }, references);
		Assert.Equal(new[] { library, indirect }, projects);
	}
}