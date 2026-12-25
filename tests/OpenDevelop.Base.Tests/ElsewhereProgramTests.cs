#nullable enable
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Whether edits can be applied to a program that was attached to in another environment, and what is said when they cannot.</summary>
public sealed class ElsewhereProgramTests : IDisposable
{
	readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("od-elsewhere-program-");
	static readonly string TestAssembly = typeof(ElsewhereProgramTests).Assembly.Location;
	static readonly Guid Build = typeof(ElsewhereProgramTests).Assembly.ManifestModule.ModuleVersionId;

	public void Dispose() => directory.Delete(true);

	string Copy(string source, string folder, string name = "App.dll")
	{
		string path = Path.Combine(directory.CreateSubdirectory(folder).FullName, name);
		File.Copy(source, path);
		return path;
	}

	[Theory]
	[InlineData("debug\n/usr/share/dotnet/dotnet\n/app\ndotnet\nApp.dll\n--port\n80\n", true, "/app/App.dll")]
	[InlineData("DEBUG\n/usr/bin/dotnet\n/\ndotnet\nexec\n/srv/App.dll\n", true, "/srv/App.dll")]
	[InlineData("\n/app/My.App\n/tmp\n./My.App\n", false, "/app/My.App.dll")]
	[InlineData("none\n/app/App\n/\n/app/App\n", false, "/app/App.dll")]
	public void TheProgram_IsReadFromItsCommandLine(string output, bool acceptsEdits, string assembly)
	{
		Assert.Equal((acceptsEdits, assembly), ElsewhereProgram.Parse(output));
	}

	[Fact]
	public void ARefusedEdit_IsExplained()
	{
		Assert.Contains("DOTNET_MODIFIABLE_ASSEMBLIES=debug", SharpDbgDeltaApplier.Explain("ApplyChanges failed with HRESULT 0x80131332 (jitFlags=x)"));
		Assert.Equal("Another failure", SharpDbgDeltaApplier.Explain("Another failure"));
	}

	[Theory]
	[InlineData("")]
	[InlineData("debug\n/usr/bin/dotnet\n/\ndotnet\nrun\n")]
	public void AProgramWithoutAnAssembly_IsRefused(string output)
	{
		Assert.Throws<IOException>(() => ElsewhereProgram.Parse(output));
	}

	[Fact]
	public void TheOutput_IsTheOneOfTheSameBuild()
	{
		string other = Copy(typeof(DapSession).Assembly.Location, "other");
		string same = Copy(TestAssembly, "same");
		Assert.Equal(same, new ElsewhereProgram(true, "/app/App.dll", Build).FindOutput([other, same], out var reason));
		Assert.Null(reason);
	}

	[Fact]
	public void WithoutHotReload_TheReasonIsSaid()
	{
		string output = Copy(TestAssembly, "same");
		string missing = Path.Combine(directory.FullName, "missing", "App.dll");
		string? Reason(ElsewhereProgram program, params string[] outputs)
		{
			Assert.Null(program.FindOutput(outputs, out var reason));
			return reason;
		}
		Assert.Contains("DOTNET_MODIFIABLE_ASSEMBLIES=debug", Reason(new(false, "/app/App.dll", Build), output));
		Assert.Contains("no project", Reason(new(true, "/app/Other.dll", Build), output));
		Assert.Contains("could not be read", Reason(new(true, "/app/App.dll", null), output));
		Assert.Contains("not the build", Reason(new(true, "/app/App.dll", Guid.NewGuid()), output));
		Assert.Contains("not the build", Reason(new(true, "/app/App.dll", Build), missing));
	}

	/// <summary>The commands themselves need a Linux process; here a script stands in for the container's tool and the process.</summary>
	[Fact]
	public async Task TheProgram_IsReadThroughTheCommandOfItsEnvironment()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The command is a shell script.");
		string tool = Path.Combine(directory.FullName, "tool.sh");
		await File.WriteAllTextAsync(tool, $$"""
			[ "$1 $2" = "exec box" ] || exit 9
			[ "$OD_TEST_TOOL" = "a b" ] && [ -n "$PATH" ] || exit 8
			case "$3" in
				sh) [ "$7" = 42 ] && printf 'debug\n/usr/bin/dotnet\n/app\ndotnet\nApp.dll\n';;
				cat) [ "$4" = /app/App.dll ] && cat "{{TestAssembly}}";;
			esac
			""", TestContext.Current.CancellationToken);
		var environment = new Dictionary<string, string> { ["OD_TEST_TOOL"] = "a b" };
		var program = await ElsewhereProgram.ReadAsync(ChildProcessStarter.Instance, "/bin/sh", [tool, "exec", "box"], 42, TestContext.Current.CancellationToken, environment);
		Assert.Equal(new ElsewhereProgram(true, "/app/App.dll", Build), program);
		await Assert.ThrowsAsync<IOException>(() => ElsewhereProgram.ReadAsync(ChildProcessStarter.Instance, "/bin/sh", [tool, "exec", "box"], 43, TestContext.Current.CancellationToken, environment));
	}
}
