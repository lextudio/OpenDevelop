using System;
using System.IO;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class RenameProjectTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("RenameProjectTests").FullName;

	public void Dispose() => Directory.Delete(folder, recursive: true);

	/// <summary>The renamed project is a new object and the old one is disposed: it must not stay the current project, or the next
	/// file that is saved asks it for its files and the solution file is not written.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void RenamedProject_TakesThePlaceOfTheCurrentOne(bool isCurrent)
	{
		string oldPath = Path.Combine(folder, "Lib.csproj"), newPath = Path.Combine(folder, "Lib2.csproj");
		File.WriteAllText(oldPath, "<Project />");
		SD.InitializeForUnitTests();
		var other = Project(Path.Combine(folder, "App.csproj"), null);
		var renamed = Project(newPath, null);
		var items = new SimpleModelCollection<ISolutionItem>();
		var solutionFolder = FileChangeWatcherTests.Answering<ISolutionFolder>.Create((name, _) => name switch {
			"get_Items" => items,
			"AddExistingProject" => renamed,
			_ => null
		});
		var project = Project(oldPath, solutionFolder);
		items.Add(project);
		var current = isCurrent ? project : other;
		SD.Services.AddService(typeof(IFileService), FileChangeWatcherTests.Answering<IFileService>.Create((_, _) => null));
		SD.Services.AddService(typeof(IProjectService), FileChangeWatcherTests.Answering<IProjectService>.Create((name, arguments) => {
			if (name == "set_CurrentProject")
				current = (IProject)arguments[0]!;
			return name == "get_CurrentProject" ? current : null;
		}));
		var projects = new SimpleModelCollection<IProject>();
		var solution = FileChangeWatcherTests.Answering<ISolution>.Create((name, _) => name switch {
			"get_Projects" => projects,
			"get_StartupEntries" => Array.Empty<StartupEntry>(),
			"get_ActiveConfiguration" => new ConfigurationAndPlatform("Debug", "Any CPU"),
			_ => null
		});

		SDExtensibilityHost.RenameProject(solution, project, newPath);

		Assert.Same(isCurrent ? renamed : other, current);
		Assert.True(File.Exists(newPath));
	}

	static IProject Project(string path, ISolutionFolder? parent)
	{
		var mapping = new ConfigurationMapping();
		return FileChangeWatcherTests.Answering<IProject>.Create((name, _) => name switch {
			"get_FileName" => FileName.Create(path),
			"get_ParentFolder" => parent,
			"get_ConfigurationMapping" => mapping,
			_ => null
		});
	}
}
