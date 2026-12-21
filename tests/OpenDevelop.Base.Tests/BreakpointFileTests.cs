using System;
using System.IO;
using Debugger.AddIn.Breakpoints;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class BreakpointFileTests
{
	[Fact]
	public void WhatABreakpointDoesByDefault_IsLeftOut_AndTheRestComesBack()
	{
		var text = BreakpointFile.Write([
			new BreakpointFileEntry { File = "src/Program.cs", Line = 12 },
			new BreakpointFileEntry { File = "src/Program.cs", Line = 20, Column = 9, Disabled = true, Condition = "x > 1", HitCondition = ">=2", Snapshot = true,
				SnapshotLimit = 5, SnapshotExpressions = ["a.Count", "b"], Filter = "ThreadId = 3", Temporary = true, Labels = ["sum"], Key = "k1", WaitFor = "k0" },
		], [new FunctionBreakpointFileEntry { Name = "Main" }]);
		Assert.Contains("\"line\": 12\n    },", text.Replace("\r\n", "\n"), StringComparison.Ordinal);
		Assert.DoesNotContain("\"column\": 0", text, StringComparison.Ordinal);
		Assert.DoesNotContain("\"disabled\": false", text, StringComparison.Ordinal);

		var (breakpoints, functions) = BreakpointFile.Read(text);
		Assert.Equal(2, breakpoints.Count);
		var second = breakpoints[1];
		Assert.Equal((20, 9, true, "x > 1", ">=2", true, 5, "ThreadId = 3", true, "k1", "k0"),
			(second.Line, second.Column, second.Disabled, second.Condition, second.HitCondition, second.Snapshot, second.SnapshotLimit, second.Filter, second.Temporary, second.Key, second.WaitFor));
		Assert.Equal(["a.Count", "b"], second.SnapshotExpressions);
		Assert.Equal(["sum"], second.Labels);
		Assert.Equal("Main", Assert.Single(functions).Name);
	}

	[Fact]
	public void CommentsAndTrailingCommas_AreRead_AndEntriesWithoutAPlaceDropped()
	{
		var (breakpoints, functions) = BreakpointFile.Read("""
			{
			  // written by hand
			  "breakpoints": [ { "file": "a.cs", "line": 3, }, { "file": "", "line": 4 }, { "file": "b.cs" } ],
			  "functionBreakpoints": [ { "name": " " } ],
			}
			""");
		Assert.Equal("a.cs", Assert.Single(breakpoints).File);
		Assert.Empty(functions);
	}

	[Theory]
	[InlineData("[]")]
	[InlineData("{ \"version\": 1 }")]
	[InlineData("{ \"version\": 2, \"breakpoints\": [] }")]
	[InlineData("not json")]
	public void AnotherFile_IsRefused(string text) => Assert.Throws<FormatException>(() => BreakpointFile.Read(text));

	[Fact]
	public void Paths_AreRelativeToTheFilesFolder_WhereTheyAreInside()
	{
		var root = Path.Combine(Path.GetTempPath(), "solution");
		var inside = Path.Combine(root, "src", "Program.cs");
		var outside = Path.Combine(Path.GetTempPath(), "other", "Lib.cs");
		Assert.Equal("src/Program.cs", BreakpointFile.RelativePath(root, inside));
		Assert.Equal(outside.Replace('\\', '/'), BreakpointFile.RelativePath(root, outside));
		Assert.Equal(inside, BreakpointFile.FullPath(root, "src/Program.cs"));
		Assert.Equal(Path.GetFullPath(outside), BreakpointFile.FullPath(root, outside.Replace('\\', '/')));
	}
}
