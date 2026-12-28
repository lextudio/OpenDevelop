using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class TaskServiceLiveTaskTests : IDisposable
{
	readonly object editor = new object();

	public TaskServiceLiveTaskTests() => TaskService.Clear();

	public void Dispose() => TaskService.Clear();

	static SDTask Error(string description) => new SDTask(null, description, 0, 0, TaskType.Error);

	[Fact]
	public void DeletedEditorAnchorIsNotReadWhileItsDeletionNotificationIsPending()
	{
		var document = new TextDocument("abc");
		var editorAnchor = document.CreateAnchor(1);
		// Model the interval after AvalonEdit deletes its anchor but before PermanentAnchor
		// receives the delayed event, without depending on the workbench document registry.
		var anchor = (PermanentAnchor)RuntimeHelpers.GetUninitializedObject(typeof(PermanentAnchor));
		typeof(PermanentAnchor).GetField("baseAnchor", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(anchor, editorAnchor);
		var task = Error("deleted");
		typeof(SDTask).GetField("position", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(task, anchor);
		typeof(SDTask).GetField("hasLocation", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(task, true);

		document.Remove(0, 2);

		Assert.True(editorAnchor.IsDeleted);
		Assert.True(anchor.IsDeleted);
		Assert.Equal(0, task.Line);
		Assert.Equal(0, task.Column);
		Assert.Contains("Line=0", task.ToString());
	}

	[Fact]
	public void TheNextResultOfAnEditorReplacesItsTasksAndKeepsUnchangedOnes()
	{
		TaskService.SetLiveTasks(editor, new[] { Error("a"), Error("b") });
		SDTask kept = TaskService.Tasks.Single(t => t.Description == "b");

		TaskService.SetLiveTasks(editor, new[] { Error("b"), Error("c") });

		Assert.Equal(new[] { "b", "c" }, TaskService.Tasks.Select(t => t.Description).ToArray());
		Assert.Same(kept, TaskService.Tasks.First());
		TaskService.SetLiveTasks(editor, Array.Empty<SDTask>());
		Assert.Empty(TaskService.Tasks);
	}

	[Fact]
	public void OnlyMatchingBuildErrorsAreRemoved()
	{
		TaskService.SetLiveTasks(editor, new[] { Error("live") });
		TaskService.Add(Error("other"));
		TaskService.Add(new SDTask(new BuildError(null, "old")));
		TaskService.Add(new SDTask(new BuildError(null, "of another project")));

		TaskService.RemoveBuildErrors(error => error.ErrorText == "old");

		Assert.Equal(new[] { "live", "other", "of another project" }, TaskService.Tasks.Select(t => t.Description).ToArray());
	}

	[Fact]
	public void EqualTasksPairUpOneToOneInListOrder()
	{
		TaskService.SetLiveTasks(editor, new[] { Error("same"), Error("other"), Error("same"), Error("same") });
		SDTask[] before = TaskService.Tasks.ToArray();

		// Two of the three equal tasks remain: the first two are kept, the third goes; a third new one is added.
		TaskService.SetLiveTasks(editor, new[] { Error("same"), Error("same"), Error("new") });

		SDTask[] after = TaskService.Tasks.ToArray();
		Assert.Equal(new[] { "same", "same", "new" }, after.Select(t => t.Description).ToArray());
		Assert.Same(before[0], after[0]);
		Assert.Same(before[2], after[1]);
	}

	[Fact]
	public void AnotherEditorsTasksAreLeftAlone()
	{
		var other = new object();
		TaskService.SetLiveTasks(other, new[] { Error("same"), Error("theirs") });
		TaskService.SetLiveTasks(editor, new[] { Error("same") });

		TaskService.SetLiveTasks(editor, new[] { Error("mine") });

		Assert.Equal(new[] { "same", "theirs", "mine" }, TaskService.Tasks.Select(t => t.Description).ToArray());
		TaskService.SetLiveTasks(other, Array.Empty<SDTask>());
		Assert.Equal(new[] { "mine" }, TaskService.Tasks.Select(t => t.Description).ToArray());
	}

	[Fact]
	public void ALargeResultIsMatchedAgainstTheOldOneByKey()
	{
		// 20,000 diagnostics of one file, then the same again with every other one replaced. Matched by a search of
		// the old list this was 400 million comparisons on the UI thread.
		SDTask[] Result(int step) => Enumerable.Range(0, 20000).Select(i => Error("d" + (i % step == 0 ? i : -i))).ToArray();
		TaskService.SetLiveTasks(editor, Result(1));
		SDTask keptFirst = TaskService.Tasks.First();

		TaskService.SetLiveTasks(editor, Result(2));

		Assert.Equal(20000, TaskService.Tasks.Count());
		Assert.Same(keptFirst, TaskService.Tasks.First());
		Assert.Equal(10000, TaskService.Tasks.Count(t => t.Description.StartsWith("d-", StringComparison.Ordinal)));
	}

	[Fact]
	public void LiveTasksOutliveABuildAndDoNotStopOne()
	{
		TaskService.SetLiveTasks(editor, new[] { Error("live") });
		TaskService.Add(Error("built"));

		TaskService.ClearExceptCommentTasks();

		Assert.Equal("live", Assert.Single(TaskService.Tasks).Description);
		Assert.Equal(1, TaskService.GetCount(TaskType.Error));
		Assert.False(TaskService.SomethingWentWrong);
		Assert.False(TaskService.HasCriticalErrors(treatWarningsAsErrors: true));
	}

	[Fact]
	public void ATaskTheBuildReportsTooIsCountedOnce()
	{
		TaskService.SetLiveTasks(editor, new[] { Error("same (CS0001)") });
		TaskService.Add(Error("same (CS0001)"));

		Assert.Equal(1, TaskService.GetCount(TaskType.Error));
		Assert.Single(TaskService.Tasks, t => !TaskService.IsRepeatedByBuild(t));
		Assert.True(TaskService.SomethingWentWrong);
	}

	[Fact]
	public void AListShowsTheBuildTaskInPlaceOfItsLiveTwinWhileTheBuildTaskExists()
	{
		TaskService.SetLiveTasks(editor, new[] { Error("same") });
		var listed = TaskService.Tasks.ToList();
		SDTask live = listed[0];
		SDTask built = Error("same");

		TaskService.Add(built);
		listed.Add(built);
		TaskService.UpdateLiveTwins(listed, built, t => !TaskService.IsRepeatedByBuild(t));
		Assert.Same(built, Assert.Single(listed));

		TaskService.Remove(built);
		listed.Remove(built);
		TaskService.UpdateLiveTwins(listed, built, t => !TaskService.IsRepeatedByBuild(t));
		Assert.Same(live, Assert.Single(listed));
	}

	[Theory]
	[InlineData(ErrorListSource.BuildAndLiveAnalysis, "built,live")]
	[InlineData(ErrorListSource.BuildOnly, "built")]
	[InlineData(ErrorListSource.LiveAnalysisOnly, "live")]
	public void TheSourceChoosesWhoseTasksAreListedAndCounted(ErrorListSource source, string expected)
	{
		TaskService.SetLiveTasks(editor, new[] { Error("live") });
		TaskService.Add(Error("built"));
		try {
			TaskService.ErrorListFilter.Source = source;

			var listed = TaskService.Tasks.Where(TaskService.ErrorListFilter.Matches).Select(t => t.Description).Order();
			Assert.Equal(expected, string.Join(",", listed));
			Assert.Equal(expected.Split(',').Length, TaskService.ListedCount(TaskType.Error));
		} finally {
			TaskService.ErrorListFilter.Source = ErrorListSource.BuildAndLiveAnalysis;
		}
	}

	[Fact]
	public void TheScopeChoosesWhatIsListed()
	{
		var filter = new ErrorListFilter { IsInCurrentProject = task => task.Description == "mine" };
		SDTask task = Error("mine");

		Assert.True(filter.Matches(task));
		filter.Scope = ErrorListScope.OpenDocuments;
		Assert.False(filter.Matches(task));
		filter.Scope = ErrorListScope.CurrentDocument;
		Assert.False(filter.Matches(task));
		filter.Scope = ErrorListScope.CurrentProject;
		Assert.True(filter.Matches(task));
		Assert.False(filter.Matches(Error("theirs")));
	}
}
