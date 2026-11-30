using ICSharpCode.PackageManagement;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class PackageConsolidationFileTransactionTests : IDisposable
{
	readonly string directory = Directory.CreateTempSubdirectory("consolidate-transaction-").FullName;
	public void Dispose() => Directory.Delete(directory, recursive: true);

	string Write(string name, string content)
	{
		string path = Path.Combine(directory, name);
		File.WriteAllText(path, content);
		return path;
	}

	[Fact]
	public void RestoresEveryFileWhenDisposedWithoutCommit()
	{
		string project = Write("App.csproj", "before project");
		string props = Write("Directory.Packages.props", "before props");

		using (new PackageConsolidationFileTransaction(new[] { project, props })) {
			File.WriteAllText(project, "after project");
			File.WriteAllText(props, "after props");
		}

		Assert.Equal("before project", File.ReadAllText(project));
		Assert.Equal("before props", File.ReadAllText(props));
	}

	[Fact]
	public void CommitKeepsEveryWrittenFile()
	{
		string project = Write("App.csproj", "before");

		using (var transaction = new PackageConsolidationFileTransaction(new[] { project })) {
			File.WriteAllText(project, "after");
			transaction.Commit();
		}

		Assert.Equal("after", File.ReadAllText(project));
	}

	[Fact]
	public void ExplicitRollbackRestoresFilesAndDisposalDoesNotWriteAgain()
	{
		string project = Write("App.csproj", "before");

		using (var transaction = new PackageConsolidationFileTransaction(new[] { project })) {
			File.WriteAllText(project, "changed");
			transaction.Rollback();
			File.WriteAllText(project, "after rollback");
		}

		Assert.Equal("after rollback", File.ReadAllText(project));
	}
}
