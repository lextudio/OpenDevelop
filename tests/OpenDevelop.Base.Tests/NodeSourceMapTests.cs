using System.IO;

using ICSharpCode.AspNetCore;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A map as tsc writes it for src/app.ts compiled to dist/app.js (generated line 2 is "function add(p) {").</summary>
public sealed class NodeSourceMapTests
{
	const string Map = "{\"version\":3,\"file\":\"app.js\",\"sourceRoot\":\"\",\"sources\":[\"../src/app.ts\"],\"names\":[],\"mappings\":\";AAEA,SAAS,GAAG,CAAC,CAAO;IAClB,MAAM,GAAG,GAAG,CAAC,CAAC,CAAC,GAAG,CAAC,CAAC,CAAC,CAAC;IACtB,OAAO,GAAG,CAAC;AACb,CAAC;AAED,OAAO,CAAC,GAAG,CAAC,GAAG,CAAC,EAAE,CAAC,EAAE,CAAC,EAAE,CAAC,EAAE,CAAC,EAAE,CAAC,CAAC,CAAC\"}";

	static readonly string Directory_ = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "maps", "dist"));

	static NodeSourceMap Load() => NodeSourceMap.Parse(Map, Directory_, Path.Combine(Directory_, "app.js"));

	[Fact]
	public void Sources_AreResolvedAgainstTheMapDirectory()
	{
		Assert.Equal(Path.GetFullPath(Path.Combine(Directory_, "..", "src", "app.ts")), Assert.Single(Load().Sources));
	}

	[Fact]
	public void GeneratedPosition_MapsBackToTheOriginalLine()
	{
		var map = Load();
		// Generated line index 2 is "    const sum = ...", the original line index 3.
		Assert.True(map.TryGetOriginal(2, 4, out string file, out int line, out _));
		Assert.EndsWith("app.ts", file);
		Assert.Equal(3, line);
		Assert.True(map.TryGetOriginal(1, 0, out _, out line, out _));
		Assert.Equal(2, line);
	}

	[Fact]
	public void OriginalLine_MapsToTheGeneratedLine_AndSkipsLinesThatEmitNothing()
	{
		var map = Load();
		string source = map.Sources[0];
		Assert.True(map.TryGetGeneratedLine(source, 3, out int generated, out _));
		Assert.Equal(2, generated);
		// Original line 0 declares an interface and emits nothing: the breakpoint moves to the first line that does.
		Assert.True(map.TryGetGeneratedLine(source, 0, out generated, out _));
		Assert.Equal(1, generated);
		Assert.False(map.TryGetGeneratedLine(source, 100, out _, out _));
		Assert.False(map.TryGetGeneratedLine(Path.Combine(Directory_, "other.ts"), 0, out _, out _));
	}

	[Fact]
	public void Garbage_IsNotAMap()
	{
		Assert.Null(NodeSourceMap.Parse("{\"version\":3}", Directory_, "x.js"));
	}
}

public sealed class WebSourceUrlPatternTests
{
	[Theory]
	[InlineData("http://localhost:5173/src/main.ts", true)]
	[InlineData("http://localhost:5173/src/main.ts?t=1700000000", true)]
	[InlineData("file:///work/app/src/main.ts", true)]
	[InlineData("http://localhost:5173/other/src/main.ts", true)]
	[InlineData("http://localhost:5173/src/main.tsx", false)]
	[InlineData("http://localhost:5173/src/xmain.ts", false)]
	[InlineData("http://localhost:5160/src/main.jd2kvrdqnz.ts", true)]
	[InlineData("http://localhost:5160/src/main.min.ts", false)]
	public void ScriptUrl_MatchesTheFilePathBelowTheWebRoot(string scriptUrl, bool expected)
	{
		string root = Path.Combine(Path.GetTempPath(), "web");
		string pattern = BlazorDebugClient.WebSourceUrlPattern(Path.Combine(root, "src", "main.ts"), root);
		Assert.Equal(expected, System.Text.RegularExpressions.Regex.IsMatch(scriptUrl, pattern));
	}

	[Fact]
	public void FileOutsideTheWebRoot_MatchesByName()
	{
		string pattern = BlazorDebugClient.WebSourceUrlPattern(Path.Combine(Path.GetTempPath(), "elsewhere", "lib.js"), Path.Combine(Path.GetTempPath(), "web"));
		Assert.Matches(pattern, "http://localhost:3000/assets/lib.js");
	}
}
