using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop.Gui.Pads;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ParallelStacksTests
{
	static ThreadStack Thread(int id, params string[] innermostFirst) => new(new DapThreadInfo { Id = id, Name = "t" + id },
		innermostFirst.Select((name, i) => new DapStackFrameInfo { Id = id * 100 + i, Name = name.TrimStart('!'), IsExternalCode = name[0] == '!', Line = id }).ToList());

	// Each box as "threads: frames", with those above it in parentheses.
	static string Describe(IEnumerable<ParallelStackNode> nodes) => string.Join(" | ", nodes.Select(n =>
		string.Join(",", n.Threads.Select(t => t.Id)) + ": " + string.Join(" ", n.Frames.Select(f => f.Text)) + (n.Children.Count == 0 ? "" : " (" + Describe(n.Children) + ")")));

	static string Build(bool external, params ThreadStack[] stacks) => Describe(ParallelStackNode.Build(stacks, external, "[ext]"));

	[Fact]
	public void ThreadsShareTheCallsTheyHaveInCommon()
	{
		Assert.Equal("1,2,3: Run Main (1,2: Work (1: A | 2: B) | 3: Wait)",
			Build(false, Thread(1, "A", "Work", "Run", "Main"), Thread(2, "B", "Work", "Run", "Main"), Thread(3, "Wait", "Run", "Main")));
		Assert.Equal("1: Main | 2: Other", Build(false, Thread(1, "Main"), Thread(2, "Other")));
	}

	[Fact]
	public void AThreadCanStopInACallAnotherGoesOnFrom()
	{
		Assert.Equal("1,2: Main (2: Work)", Build(false, Thread(1, "Main"), Thread(2, "Work", "Main")));
	}

	[Fact]
	public void ExternalFramesAreOneLineUnlessShown()
	{
		var first = Thread(1, "!Wait", "!Sleep", "Work", "!Start");
		var second = Thread(2, "!Poll", "Work", "!Start");
		Assert.Equal("1,2: [ext] Work [ext]", Build(false, first, second));
		Assert.Equal("1,2: Work Start (1: Wait Sleep | 2: Poll)", Build(true, first, second));

		// The line stands for the innermost hidden frame, and each thread has its own.
		var line = ParallelStackNode.Build(new[] { first, second }, false, "[ext]")[0].Frames[0];
		Assert.True(line.IsExternalCode);
		Assert.Equal((100, 200), (line.FrameOf(1).Id, line.FrameOf(2).Id));
		Assert.Null(line.FrameOf(3));
	}

	[Fact]
	public void ParallelWatch_FindsEveryCallOfTheMethod()
	{
		var stacks = new[] { Thread(1, "Leaf", "Walk", "Walk", "Main"), Thread(2, "Walk", "Start"), Thread(3, "Wait") };
		Assert.Equal(new[] { (1, 101), (1, 102), (2, 200) }, ParallelWatchCall.Find(stacks, stacks[1].Frames[0]).Select(c => (c.Thread.Id, c.Frame.Id)));

		// A method of the same name in another file is another one.
		stacks[1].Frames[0].FilePath = "Other.cs";
		Assert.Equal(2, ParallelWatchCall.Find(stacks, stacks[0].Frames[1]).Count);
	}

	[Fact]
	public void AThreadWithoutFramesIsLeftOut() => Assert.Equal("", Build(false, Thread(1)));
}
