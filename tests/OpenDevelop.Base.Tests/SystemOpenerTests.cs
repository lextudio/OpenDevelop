using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using ICSharpCode.SharpDevelop;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Commands;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Commands;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Where the system opens nothing through a process, links go to the registered service.</summary>
[Collection(ProcessWideStateCollection.Name)]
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

	static ProcessStartInfo ShowCommand(string path, bool windows, bool macOS) => (ProcessStartInfo)typeof(ShellOpener)
		.GetMethod("ShowCommand", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { path, windows, macOS })!;

	[Fact]
	public void TheShell_SelectsTheFile_WhereTheFileManagerCan()
	{
		var explorer = ShowCommand(@"C:\some folder\a,b.cs", windows: true, macOS: false);
		Assert.Equal("explorer.exe", explorer.FileName);
		Assert.Equal(@"/select,""C:\some folder\a,b.cs""", explorer.Arguments);
		Assert.Empty(explorer.ArgumentList);

		var finder = ShowCommand("/some folder/a.cs", windows: false, macOS: true);
		Assert.Equal("open", finder.FileName);
		Assert.Equal(new[] { "-R", "/some folder/a.cs" }, finder.ArgumentList);

		string file = Path.Combine(Path.GetTempPath(), "some folder", "a.cs");
		var linux = ShowCommand(file, windows: false, macOS: false);
		Assert.Equal(Path.GetDirectoryName(file), linux.FileName);
		Assert.True(linux.UseShellExecute);
	}

	[Fact]
	public void AServiceThatCannotSelect_OpensTheFolderOfTheFile()
	{
		string file = Path.Combine(Path.GetTempPath(), "some folder", "a.cs");
		((ISystemOpener)tablet).ShowInFolder(file);
		Assert.Equal(new[] { "folder " + Path.GetDirectoryName(file) }, tablet.Opened);
	}

	/// <summary>Answers these getters; everything else is null or false.</summary>
	public class Getters : DispatchProxy
	{
		public Dictionary<string, object> Values = new();
		protected override object? Invoke(MethodInfo? method, object?[]? args)
			=> Values.TryGetValue(method!.Name, out var value) ? value
				: method.ReturnType.IsValueType && method.ReturnType != typeof(void) ? Activator.CreateInstance(method.ReturnType) : null;
	}

	static T Fake<T>(string getter, object value) where T : class
	{
		var proxy = DispatchProxy.Create<T, Getters>();
		((Getters)(object)proxy).Values["get_" + getter] = value;
		return proxy;
	}

	[Fact]
	public void TheFolderOfTheProject_GoesToTheService_AndARefusalIsTold()
	{
		string folder = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
		var (messages, fake) = AddInTestSupport.FakeMessageService.Create();
		SD.Services.AddService(typeof(IMessageService), messages);
		SD.Services.AddService(typeof(ISystemOpener), tablet);
		SD.Services.AddService(typeof(IProjectService), Fake<IProjectService>("CurrentProject", Fake<IProject>("Directory", DirectoryName.Create(folder))));

		new OpenProjectFolder().Run();
		Assert.Equal(new[] { "folder " + DirectoryName.Create(folder) }, tablet.Opened);

		tablet.Refuses = true;
		new OpenProjectFolder().Run();
		Assert.Contains("No program opens this.", Assert.Single(fake.Calls));
	}

	[Fact]
	public void TheDecompiler_ShowsOneFilePerFolder_ThroughTheService()
	{
		SD.Services.AddService(typeof(ISystemOpener), tablet);
		string root = Directory.CreateTempSubdirectory("od-opener").FullName;
		try {
			string[] files = new[] { "a/1.dll", "a/2.dll", "b/3.dll" }.Select(f => Path.Combine(root, f.Replace('/', Path.DirectorySeparatorChar))).ToArray();
			foreach (string file in files) {
				Directory.CreateDirectory(Path.GetDirectoryName(file)!);
				File.WriteAllText(file, "");
			}
			Assembly.Load("OpenDevelop.AssemblyProjects").GetType("ICSharpCode.ILSpy.Util.ShellHelper", throwOnError: true)!
				.GetMethod("OpenFolderAndSelectItems")!.Invoke(null, new object[] { files });
			Assert.Equal(new[] { "folder " + Path.Combine(root, "a"), "folder " + Path.Combine(root, "b") }, tablet.Opened);
		} finally {
			Directory.Delete(root, true);
		}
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
