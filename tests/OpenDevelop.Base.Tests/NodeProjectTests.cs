using System;
using System.IO;
using System.Linq;

using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class NodeProjectTests : IDisposable
{
	readonly string root = Path.Combine(Path.GetTempPath(), "NodeProject-" + Guid.NewGuid().ToString("N"));

	public NodeProjectTests() => Directory.CreateDirectory(root);

	public void Dispose()
	{
		try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
	}

	void Write(string name, string text) => File.WriteAllText(Path.Combine(root, name), text);

	[Fact]
	public void AFolderWithoutManifests_IsNotANodeProject()
	{
		Assert.Null(NodeProject.Load(root));
		Assert.Null(NodeProject.Load(Path.Combine(root, "missing")));
	}

	[Fact]
	public void PackageJson_ProvidesNameScriptsInFileOrder_AndIgnoresNonStringScripts()
	{
		Write("package.json", """
			{ "name": "demo", "version": "1.2.3", "type": "module", "main": "dist/index.js",
			  "scripts": { "build": "tsc -p .", "test": "vitest", "broken": 7, "start": "node dist/index.js", } }
			""");
		var project = NodeProject.Load(root);
		Assert.NotNull(project);
		Assert.Null(project.Error);
		Assert.Equal("demo", project.Name);
		Assert.Equal("1.2.3", project.Version);
		Assert.Equal("module", project.ModuleType);
		Assert.Equal("dist/index.js", project.Main);
		Assert.Equal(new[] { "build", "test", "start" }, project.Scripts.Select(s => s.Name).ToArray());
		Assert.Equal("tsc -p .", project.Scripts[0].Command);
	}

	[Fact]
	public void ATsConfigAlone_IsAProjectWithoutScripts()
	{
		Write("tsconfig.json", "{ /* comment */ \"compilerOptions\": {} }");
		var project = NodeProject.Load(root);
		Assert.NotNull(project);
		Assert.Null(project.PackageJsonPath);
		Assert.NotNull(project.TsConfigPath);
		Assert.Empty(project.Scripts);
	}

	[Fact]
	public void ACorruptPackageJson_StillLoads_WithAnError()
	{
		Write("package.json", "{ not json");
		var project = NodeProject.Load(root);
		Assert.NotNull(project);
		Assert.NotNull(project.Error);
		Assert.Empty(project.Scripts);
	}

	[Theory]
	[InlineData("{\"packageManager\":\"pnpm@9.1.0\"}", null, "pnpm")]
	[InlineData("{}", "yarn.lock", "yarn")]
	[InlineData("{}", "pnpm-lock.yaml", "pnpm")]
	[InlineData("{}", "bun.lockb", "bun")]
	[InlineData("{}", "package-lock.json", "npm")]
	[InlineData("{}", null, "npm")]
	[InlineData("{\"packageManager\":\"yarn@4\"}", "pnpm-lock.yaml", "yarn")]
	[InlineData("{\"packageManager\":\"evil@1\"}", null, "npm")]
	public void PackageManager_ComesFromTheFieldThenTheLockFile(string packageJson, string lockFile, string expected)
	{
		Write("package.json", packageJson);
		if (lockFile != null)
			Write(lockFile, "");
		Assert.Equal(expected, NodeProject.Load(root).PackageManager);
	}

	[Fact]
	public void TheOverrideVariable_NamesTheNodeExecutable()
	{
		string fake = Path.Combine(root, "node-fake");
		File.WriteAllText(fake, "");
		string before = Environment.GetEnvironmentVariable(NodeRuntimeLocator.OverrideVariable);
		try {
			Environment.SetEnvironmentVariable(NodeRuntimeLocator.OverrideVariable, fake);
			Assert.Equal(fake, NodeRuntimeLocator.TryFindNode());
		} finally {
			Environment.SetEnvironmentVariable(NodeRuntimeLocator.OverrideVariable, before);
		}
	}
}
