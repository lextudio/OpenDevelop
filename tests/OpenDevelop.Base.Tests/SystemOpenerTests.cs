using System;
using System.Collections.Generic;
using System.Reflection;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Commands;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Where the system opens nothing through a process, links go to the registered service.</summary>
public sealed class SystemOpenerTests : IDisposable
{
	sealed class Tablet : ISystemOpener
	{
		public readonly List<string> Opened = new();
		public bool Refuses;

		public void OpenLink(string address) => Add("link " + address);
		public void OpenFile(string path) => Add("file " + path);
		public void OpenFolder(string path) => Add("folder " + path);

		void Add(string what)
		{
			if (Refuses)
				throw new InvalidOperationException("No program opens this.");
			Opened.Add(what);
		}
	}

	readonly Tablet tablet = new();

	public SystemOpenerTests() => SD.InitializeForUnitTests();

	public void Dispose() => SD.InitializeForUnitTests();

	[Fact]
	public void WithoutAService_TheShellOpens()
	{
		Assert.Null(ShellOpener.Registered);
		Assert.Same(ShellOpener.Instance, ShellOpener.Current);
	}

	[Fact]
	public void AWebItemOfTheMenu_GoesToTheService()
	{
		SD.Services.AddService(typeof(ISystemOpener), tablet);

		new LinkCommand("https://example.org/a?b=c d").Execute(null);

		Assert.Equal(new[] { "link https://example.org/a?b=c d" }, tablet.Opened);
	}

	static bool ShowDocument(string address) => (bool)typeof(SD).Assembly
		.GetType("ICSharpCode.SharpDevelop.LanguageServices.Lsp.LspUserInterface", throwOnError: true)!
		.GetMethod("Open", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object?[] { address, true, null })!;

	[Fact]
	public void APageOfALanguageServer_GoesToTheService_AndARefusalIsAnswered()
	{
		SD.Services.AddService(typeof(ISystemOpener), tablet);

		Assert.True(ShowDocument("https://example.org/help"));
		Assert.Equal(new[] { "link https://example.org/help" }, tablet.Opened);

		tablet.Refuses = true;
		Assert.False(ShowDocument("https://example.org/help"));
	}
}
