using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A new project shows no errors until its first restore has ended and the language service has the references.</summary>
[Collection(nameof(UnrestoredProjectsTests))]
public class UnrestoredProjectsTests
{
	const string Project = "/tmp/New/New.csproj";

	[Fact]
	public async Task ErrorsAreHeldBackUntilTheReferencesHaveArrived()
	{
		var push = new TaskCompletionSource();
		var restore = new TaskCompletionSource();
		var pushOfRestored = new TaskCompletionSource();
		var restoreAsked = new TaskCompletionSource();
		var pushAskedAgain = new TaskCompletionSource();
		int pushes = 0;
		var waiting = UnrestoredProjects.WaitAsync([Project], () => {
			if (pushes++ == 0)
				return push.Task;
			pushAskedAgain.SetResult();
			return pushOfRestored.Task;
		}, () => { restoreAsked.SetResult(); return restore.Task; });
		Assert.True(UnrestoredProjects.Contains(Project));
		Assert.False(UnrestoredProjects.Contains("/tmp/Other/Other.csproj"));
		Assert.False(UnrestoredProjects.Contains(null));

		push.SetResult();
		await restoreAsked.Task;
		Assert.True(UnrestoredProjects.Contains(Project));

		restore.SetResult();
		await pushAskedAgain.Task;
		Assert.True(UnrestoredProjects.Contains(Project));

		pushOfRestored.SetResult();
		Assert.True(await waiting);
		Assert.False(UnrestoredProjects.Contains(Project));
	}

	[Fact]
	public async Task AFailureLetsTheErrorsThrough()
	{
		Assert.True(await UnrestoredProjects.WaitAsync([Project], () => Task.CompletedTask, () => Task.FromException(new InvalidOperationException())));
		Assert.False(UnrestoredProjects.Contains(Project));
	}

	[Fact]
	public async Task AnOldWaitDoesNotEndTheOneOfAProjectOpenedAgain()
	{
		var first = new TaskCompletionSource();
		var second = new TaskCompletionSource();
		var old = UnrestoredProjects.WaitAsync([Project], () => Task.CompletedTask, () => first.Task);
		UnrestoredProjects.Clear();
		Assert.False(UnrestoredProjects.Contains(Project));
		var current = UnrestoredProjects.WaitAsync([Project], () => Task.CompletedTask, () => second.Task);

		first.SetResult();
		Assert.False(await old);
		Assert.True(UnrestoredProjects.Contains(Project));

		second.SetResult();
		Assert.True(await current);
		Assert.False(UnrestoredProjects.Contains(Project));
	}
}
