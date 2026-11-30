using ICSharpCode.SharpDevelop.NuGet;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class NuGetResolvedDependencyGraphTests : IDisposable
{
	readonly string directory = Directory.CreateTempSubdirectory("nuget-assets-").FullName;
	public void Dispose() => Directory.Delete(directory, recursive: true);

	[Fact]
	public void ReadsResolvedDirectAndTransitivePackagesForEveryTarget()
	{
		string assets = Path.Combine(directory, "project.assets.json");
		File.WriteAllText(assets, """
{
  "version": 3,
  "targets": {
    "net8.0": {
      "Direct/2.0.0": { "type": "package", "dependencies": { "Transitive": "[1.0.0]" } },
      "Transitive/1.0.0": { "type": "package" },
      "Project/1.0.0": { "type": "project" }
    },
    "net9.0": {
      "Direct/3.0.0": { "type": "package" },
      "Only.Transitive/1.0.0": { "type": "package" }
    }
  },
  "projectFileDependencyGroups": {
    "net8.0": [ "Direct >= 2.0.0" ],
    "net9.0": [ "Direct (>= 3.0.0)" ]
  }
}
""");

		NuGetResolvedDependencyGraph graph = NuGetResolvedDependencyGraph.Read(assets);

		Assert.Equal(new[] { "net8.0", "net9.0" }, graph.Targets.Select(target => target.Name));
		var net8 = graph.Targets[0].Packages;
		Assert.Equal(new[] { "Direct", "Transitive" }, net8.Select(package => package.Id));
		Assert.True(net8.Single(package => package.Id == "Direct").IsDirect);
		Assert.Equal("2.0.0", net8.Single(package => package.Id == "Direct").Version);
		Assert.Equal(new[] { "Transitive" }, net8.Single(package => package.Id == "Direct").Dependencies);
		Assert.False(net8.Single(package => package.Id == "Transitive").IsDirect);
		Assert.True(graph.Targets[1].Packages.Single(package => package.Id == "Direct").IsDirect);
		Assert.False(graph.Targets[1].Packages.Single(package => package.Id == "Only.Transitive").IsDirect);
	}

	[Fact]
	public void EmptyOrMissingDependencyGroupsLeavePackagesTransitive()
	{
		string assets = Path.Combine(directory, "project.assets.json");
		File.WriteAllText(assets, """{ "version": 3, "targets": { "net8.0": { "Transitive/1.0.0": { "type": "package" } } } }""");

		var package = Assert.Single(Assert.Single(NuGetResolvedDependencyGraph.Read(assets).Targets).Packages);

		Assert.False(package.IsDirect);
	}

	[Fact]
	public void MatchesAFullFrameworkNameInTheProjectDependencyGroup()
	{
		string assets = Path.Combine(directory, "project.assets.json");
		File.WriteAllText(assets, """
{
  "version": 3,
  "targets": { "net8.0": { "Direct/1.0.0": { "type": "package" } } },
  "projectFileDependencyGroups": { ".NETCoreApp,Version=v8.0": [ "Direct >= 1.0.0" ] }
}
""");

		var package = Assert.Single(Assert.Single(NuGetResolvedDependencyGraph.Read(assets).Targets).Packages);

		Assert.True(package.IsDirect);
	}

	[Fact]
	public void PrefersTheFrameworkTargetOverRuntimeIdentifierDuplicates()
	{
		string assets = Path.Combine(directory, "project.assets.json");
		File.WriteAllText(assets, """
{
  "version": 3,
  "targets": {
    "net8.0": { "Direct/1.0.0": { "type": "package" } },
    "net8.0/linux-x64": { "Direct/1.0.0": { "type": "package" }, "Runtime.Only/1.0.0": { "type": "package" } }
  },
  "projectFileDependencyGroups": { "net8.0": [ "Direct >= 1.0.0" ] }
}
""");

		var target = Assert.Single(NuGetResolvedDependencyGraph.Read(assets).Targets);

		Assert.Equal("net8.0", target.Name);
		Assert.Equal(new[] { "Direct" }, target.Packages.Select(package => package.Id));
	}
}
