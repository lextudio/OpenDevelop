using System;
using System.IO;
using System.Reflection;
using Debugger.AddIn.Service.Dap;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// A debuggee is held at startup with DOTNET_DefaultDiagnosticPortSuspend=1. The startup hook DapSession adds removes that variable
/// once the debugger has resumed the process, so the debuggee's own child processes do not inherit it and hang.
/// </summary>
public sealed class DebuggeeStartupHookTests
{
	static readonly char Separator = Path.PathSeparator;

	static string RepositoryRoot()
	{
		for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
			if (File.Exists(Path.Combine(directory.FullName, "AddIns", "Debugger", "Debugger.AddIn.addin")))
				return directory.FullName;
		throw new DirectoryNotFoundException("The repository root (AddIns/Debugger) was not found above " + AppContext.BaseDirectory);
	}

	[Fact]
	public void TheHookGoesFirstAndOnceWhateverHooksAlreadyRun()
	{
		const string hook = "/addins/OpenDevelop.Debugger.StartupHook.dll";
		Assert.Equal(hook, DapSession.WithStartupHook(null, hook));
		Assert.Equal(hook, DapSession.WithStartupHook("", hook));
		Assert.Equal(hook + Separator + "/agent/Hot.dll", DapSession.WithStartupHook("/agent/Hot.dll", hook));
		Assert.Equal(hook + Separator + "/agent/Hot.dll", DapSession.WithStartupHook(hook + Separator + "/agent/Hot.dll", hook));
		Assert.Equal(hook + Separator + "/a.dll" + Separator + "/b.dll", DapSession.WithStartupHook("/a.dll" + Separator + Separator + "/b.dll", hook));
	}

	[Fact]
	public void TheDeployedHookClearsTheSuspendVariableAndRemovesItselfButKeepsOtherHooks()
	{
		// Where the IDE loads Debugger.AddIn from (the test's own bin holds only a copy of the add-in, not its deployment).
		var hookPath = Path.Combine(RepositoryRoot(), "AddIns", "Debugger", Path.GetFileName(DapSession.StartupHookPath));
		Assert.True(File.Exists(hookPath), "The startup hook is deployed beside Debugger.AddIn: " + hookPath);
		var assembly = Assembly.LoadFrom(hookPath);
		var initialize = assembly.GetType("StartupHook", throwOnError: true)!.GetMethod("Initialize", BindingFlags.Static | BindingFlags.NonPublic)!;
		var savedSuspend = Environment.GetEnvironmentVariable("DOTNET_DefaultDiagnosticPortSuspend");
		var savedHooks = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS");
		try {
			Environment.SetEnvironmentVariable("DOTNET_DefaultDiagnosticPortSuspend", "1");
			Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", DapSession.WithStartupHook("/agent/Hot.dll", assembly.Location));

			initialize.Invoke(null, null);

			Assert.Null(Environment.GetEnvironmentVariable("DOTNET_DefaultDiagnosticPortSuspend"));
			Assert.Equal("/agent/Hot.dll", Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS"));
		} finally {
			Environment.SetEnvironmentVariable("DOTNET_DefaultDiagnosticPortSuspend", savedSuspend);
			Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", savedHooks);
		}
	}
}
