using System;
using System.IO;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What <see cref="ProjectChangeWatcher"/> takes for a change by another program when its postponed start is complete.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class ProjectChangeWatcherTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("od-watcher").FullName;

	string ProjectFile => Path.Combine(folder, "App.csproj");

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		Directory.Delete(folder, true);
	}

	void Write(int minute)
	{
		File.WriteAllText(ProjectFile, "<Project />");
		File.SetLastWriteTimeUtc(ProjectFile, new DateTime(2026, 1, 1, 0, minute, 0, DateTimeKind.Utc));
	}

	[Fact]
	public void MissingProject_IsNotAChange()
	{
		using var watcher = new ProjectChangeWatcher(ProjectFile);
		Assert.False(watcher.LastWriteTimeHasChanged());
	}

	[Fact]
	public void ProjectThatAppears_IsAChange()
	{
		using var watcher = new ProjectChangeWatcher(ProjectFile);
		Write(1);
		Assert.True(watcher.LastWriteTimeHasChanged());
	}

	[Fact]
	public void WrittenOrDeletedProject_IsAChange()
	{
		Write(1);
		using var watcher = new ProjectChangeWatcher(ProjectFile);
		Assert.False(watcher.LastWriteTimeHasChanged());
		Write(2);
		Assert.True(watcher.LastWriteTimeHasChanged());
		File.Delete(ProjectFile);
		Assert.True(watcher.LastWriteTimeHasChanged());
	}

	[Fact]
	public void RenamedProject_IsNotAChange()
	{
		Write(1);
		using var watcher = new ProjectChangeWatcher(Path.Combine(folder, "Old.csproj"));
		watcher.Rename(ProjectFile);
		Assert.False(watcher.LastWriteTimeHasChanged());
	}

	[UIFact]
	public void OwnSaveBeforeThePostponedStart_IsNotAChange()
	{
		Write(1);
		FileChangeWatcherTests.StartIdeWithAnActiveWindow();
		using var watcher = new ProjectChangeWatcher(ProjectFile);
		using (ProjectChangeWatcher.DeferEnabling()) {
			watcher.Enable();
			watcher.Disable();
			Write(2);
			watcher.Enable();
			Assert.False(watcher.LastWriteTimeHasChanged());
			Write(3);
			Assert.True(watcher.LastWriteTimeHasChanged());
		}
	}
}
