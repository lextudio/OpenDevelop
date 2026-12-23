using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>"Open in Terminal" of the Project Browser and "Open Command Prompt Here" of a file tab; the latter started cmd.exe on every system.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class TerminalOpenerTests : IDisposable
{
	sealed class Pad : ITerminalHost
	{
		public readonly List<string> Opened = new();
		public Task OpenTerminalAsync(string workingDirectory)
		{
			Opened.Add(workingDirectory);
			return Task.CompletedTask;
		}
		public Task OpenTerminalAsync(TerminalLaunchRequest request) => throw new NotSupportedException();
	}

	/// <summary>A workspace that is not trusted: every question is answered with false.</summary>
	public class Restricted : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? method, object?[]? args)
			=> method!.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
	}

	readonly Pad pad = new();

	public TerminalOpenerTests()
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(ITerminalHost), pad);
	}

	public void Dispose() => SD.InitializeForUnitTests();

	[Fact]
	public void TheTerminalPad_IsUsedWhenItIsThere()
	{
		TerminalOpener.OpenIn("/some folder");
		Assert.Equal(new[] { "/some folder" }, pad.Opened);
	}

	[Fact]
	public void ARestrictedWorkspace_OpensNone()
	{
		SD.Services.AddService(typeof(IWorkspaceTrustService), DispatchProxy.Create<IWorkspaceTrustService, Restricted>());
		TerminalOpener.OpenIn("/some folder");
		Assert.Empty(pad.Opened);
	}

	static ProcessStartInfo SystemTerminal(string directory, bool windows, bool macOS) => (ProcessStartInfo)typeof(TerminalOpener)
		.GetMethod("SystemTerminal", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { directory, windows, macOS })!;

	[Fact]
	public void WithoutThePad_EachSystemStartsItsOwnTerminal()
	{
		var windows = SystemTerminal(@"C:\some folder", windows: true, macOS: false);
		Assert.Equal("wt.exe", windows.FileName);
		Assert.Equal(@"-d ""C:\some folder""", windows.Arguments);

		var macOS = SystemTerminal("/some folder", windows: false, macOS: true);
		Assert.Equal("open", macOS.FileName);
		Assert.Equal(new[] { "-a", "Terminal", "/some folder" }, macOS.ArgumentList);

		var linux = SystemTerminal("/some folder", windows: false, macOS: false);
		Assert.Equal("x-terminal-emulator", linux.FileName);
		Assert.Equal("/some folder", linux.WorkingDirectory);
	}
}
