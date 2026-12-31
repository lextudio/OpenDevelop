using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Window > Apply Window Layout: after "Documents only" the layout in use can be chosen again to get its arrangement back.
public sealed class ReplacedArrangementsTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("replaced-arrangements-").FullName;

	public void Dispose() => Directory.Delete(folder, recursive: true);

	ReplacedArrangements Replaced => new(Path.Combine(folder, "replaced"));

	static Action<string> Content(string text) => file => File.WriteAllText(file, text);

	[Fact]
	public void TheFirstArrangement_IsKept_OverSeveralAppliedLayouts()
	{
		Assert.Null(Replaced.Find("Default.xml"));
		Replaced.Keep("Default.xml", Content("the user's own"));
		Replaced.Keep("Default.xml", Content("documents only"));
		Replaced.Keep("ILSpy.xml", Content("another"));

		Assert.Equal("the user's own", File.ReadAllText(Replaced.Find("Default.xml")!));
		Assert.Equal("another", File.ReadAllText(Replaced.Find("ILSpy.xml")!));
	}

	[Fact]
	public void AfterItIsForgotten_TheNextOneIsKept()
	{
		Replaced.Forget("Default.xml");
		Replaced.Keep("Default.xml", Content("a"));
		Replaced.Forget("Default.xml");
		Assert.Null(Replaced.Find("Default.xml"));

		Replaced.Keep("Default.xml", Content("b"));
		Assert.Equal("b", File.ReadAllText(Replaced.Find("Default.xml")!));
	}
}
