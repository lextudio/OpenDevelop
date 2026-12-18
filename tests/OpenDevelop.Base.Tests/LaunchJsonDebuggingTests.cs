using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

// F5 with a .vscode/launch.json: which configuration the debugger picks, which provider gets it, and what an extension's
// provider is given.
[Collection(ProcessWideStateCollection.Name)]
public sealed class LaunchJsonDebuggingTests : IDisposable
{
	readonly string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "LaunchJson-" + Guid.NewGuid().ToString("N")));

	public LaunchJsonDebuggingTests()
	{
		Directory.CreateDirectory(Path.Combine(root, ".vscode"));
		LaunchConfigurations.SelectedName = null;
	}

	public void Dispose()
	{
		LaunchConfigurations.SelectedName = null;
		try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
	}

	sealed class Provider(string type) : IDebugConfigurationProvider
	{
		public bool CanDebug(LaunchConfiguration configuration) => configuration.Type == type;
		public Task StartAsync(LaunchConfiguration configuration, string root) => Task.CompletedTask;
	}

	IReadOnlyList<LaunchConfiguration> Load(string json)
	{
		File.WriteAllText(LaunchConfigurations.PathOf(root), json);
		var configurations = LaunchConfigurations.Load(root, out string error);
		Assert.Null(error);
		return configurations;
	}

	const string Mixed = """
		{
		  "configurations": [
		    { "type": "coreclr", "request": "launch", "name": "Unknown" },
		    { "type": "firefox", "request": "launch", "name": "Firefox", "file": "${workspaceFolder}/index.html" },
		    { "type": "python", "request": "attach", "name": "Python" },
		  ]
		}
		""";

	[Fact]
	public void TheFirstConfigurationAProviderDebugs_IsChosen_AndAnUnknownTypeIsSkipped()
	{
		var configurations = Load(Mixed);
		IDebugConfigurationProvider firefox = new Provider("firefox"), python = new Provider("python");
		var (configuration, provider) = LaunchJsonDebugging.Choose(configurations, [python, firefox]);
		Assert.Equal(("Firefox", firefox), (configuration.Name, provider));

		// The selected configuration wins when a provider debugs it, whatever its request.
		LaunchConfigurations.SelectedName = "Python";
		var selected = LaunchJsonDebugging.Choose(configurations, [python, firefox]);
		Assert.Equal(("Python", python), (selected.Configuration.Name, selected.Provider));
		// A selected configuration no provider debugs falls back to the first one that is debugged.
		LaunchConfigurations.SelectedName = "Unknown";
		Assert.Equal("Firefox", LaunchJsonDebugging.Choose(configurations, [python, firefox]).Configuration.Name);
	}

	[Fact]
	public void NoProviderForAnyConfiguration_ChoosesNothing()
	{
		var (configuration, provider) = LaunchJsonDebugging.Choose(Load(Mixed), [new Provider("node")]);
		Assert.Null(configuration);
		Assert.Null(provider);
	}

	[Fact]
	public void TheFirstProviderThatDebugsAConfiguration_TakesIt_SoABuiltInTypeStaysBuiltIn()
	{
		var configuration = Load(Mixed)[1];
		IDebugConfigurationProvider first = new Provider("firefox"), second = new ExtensionDebugConfigurationProvider(() => typeof(object), "firefox");
		Assert.Same(first, LaunchJsonDebugging.Find(configuration, [first, second]));
		Assert.Same(second, LaunchJsonDebugging.Find(configuration, [second, first]));
		Assert.Null(LaunchJsonDebugging.Find(null!, [first]));
	}

	[Fact]
	public void AnExtensionProvider_IsGivenTheWholeEntry_WithItsVariablesExpanded()
	{
		Environment.SetEnvironmentVariable("OD_LAUNCH_JSON_TEST", "from-env");
		try {
			var configuration = Load("""
				{
				  "configurations": [
				    {
				      "type": "firefox", "request": "launch", "name": "Page",
				      "file": "${workspaceFolder}/index.html",
				      "pathMappings": [ { "url": "http://localhost/${workspaceFolderBasename}", "path": "${workspaceFolder}${/}src" } ],
				      "preferences": { "devtools.debugger.prefer": "${env:OD_LAUNCH_JSON_TEST}", "count": 3, "on": true }
				    }
				  ]
				}
				""")[0];
			var context = ExtensionDebugConfigurationProvider.CreateContext(configuration, root + Path.DirectorySeparatorChar);
			Assert.Equal((root, "Page", "firefox", "launch"), (context.WorkspaceFolder, context.Name, context.Type, context.Request));
			var json = JsonDocument.Parse(context.Configuration).RootElement;
			Assert.Equal(root + "/index.html", json.GetProperty("file").GetString());
			var mapping = json.GetProperty("pathMappings")[0];
			Assert.Equal("http://localhost/" + Path.GetFileName(root), mapping.GetProperty("url").GetString());
			Assert.Equal(root + Path.DirectorySeparatorChar + "src", mapping.GetProperty("path").GetString());
			var preferences = json.GetProperty("preferences");
			Assert.Equal("from-env", preferences.GetProperty("devtools.debugger.prefer").GetString());
			Assert.Equal((3, true), (preferences.GetProperty("count").GetInt32(), preferences.GetProperty("on").GetBoolean()));
			// name, type and request stay in, as VS Code passes them to the adapter.
			Assert.Equal(("Page", "firefox", "launch"), (json.GetProperty("name").GetString(), json.GetProperty("type").GetString(), json.GetProperty("request").GetString()));
		} finally {
			Environment.SetEnvironmentVariable("OD_LAUNCH_JSON_TEST", null);
		}
	}

	[Fact]
	public void ANodeConfiguration_NeedsNoPackageJson()
	{
		var configuration = Load("""
			{ "configurations": [ { "type": "node", "request": "launch", "name": "Tool", "program": "${workspaceFolder}/tool.js", "args": ["x"] } ] }
			""")[0];
		var request = NodeScriptRunner.CreateLaunchRequest(root, configuration, "/usr/bin/node");
		Assert.NotNull(request);
		Assert.Equal(new[] { Path.Combine(root, "tool.js"), "x" }, request.Arguments.ToArray());
		Assert.Null(NodeScriptRunner.CreateLaunchRequest((NodeProject)null!, configuration, "/usr/bin/node"));
	}
}
