using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using Nerdbank.Streams;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The C# host where the IDE cannot start it as a program: the application's starter runs it and gives the IDE a stream.</summary>
public class RoslynHostStarterTests
{
	/// <summary>Runs the real host in this process for one name; every other host of this test run stays a child process.</summary>
	sealed class InProcessStarter(string name) : IDesignerHostStarter
	{
		public int Started;
		public IDesignerHostConnection? Last;

		public bool CanStart(string hostAssembly) => hostAssembly == name || ProcessDesignerHostStarter.Instance.CanStart(hostAssembly);

		public Task<IDesignerHostConnection> StartAsync(DesignerHostStart start, CancellationToken cancellationToken)
		{
			if (start.HostAssembly != name)
				return ProcessDesignerHostStarter.Instance.StartAsync(start, cancellationToken);
			Started++;
			var (ide, host) = FullDuplexStream.CreatePair();
			var program = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "RoslynHost", "ICSharpCode.Roslyn.Host.dll"))
				.GetType("ICSharpCode.SharpDevelop.LanguageServices.Host.Program", true)!;
			var run = program.GetMethod("RunAsync", BindingFlags.Public | BindingFlags.Static)!.CreateDelegate<Func<Stream, Task>>();
			return Task.FromResult(Last = new Connection(ide, run(host)));
		}
	}

	sealed class Connection(Stream stream, Task running) : IDesignerHostConnection, IDesignerHostFiles
	{
		public List<string> Files { get; } = [];
		public void Send(IReadOnlyCollection<string> fileNames) => Files.AddRange(fileNames);
		public Stream Stream => stream;
		public int? ProcessId => null;
		public bool HasExited => running.IsCompleted;
		public Task<int?> Exited { get; } = running.ContinueWith(_ => (int?)null, TaskScheduler.Default);
		public void Kill() => stream.Dispose();
		public void Dispose() => stream.Dispose();
	}

	[Fact]
	public async Task The_applications_starter_serves_the_csharp_service_and_replaces_a_host_that_ended()
	{
		var token = TestContext.Current.CancellationToken;
		string name = "in-process-" + Guid.NewGuid().ToString("N");
		var starter = new InProcessStarter(name);
		var before = DesignerHostProcessClient.DefaultStarter;
		DesignerHostProcessClient.DefaultStarter = starter;
		try {
			using var transport = new RecoveringRoslynTransport(() => new RoslynHostProcessTransport(name, TimeSpan.FromSeconds(60)));
			var protocol = new RemoteRoslynLanguageProtocol(transport);
			string file = Path.Combine(Path.GetTempPath(), name, "RoundTrip.cs");
			string project = Path.ChangeExtension(file, ".csproj");
			string library = Path.ChangeExtension(file, ".dll");
			const string text = "class RoundTrip { void Target() { } void Caller() { Target(); } }";
			var document = new TextDocumentIdentifier(file, "net11.0");
			await protocol.RoslynProjectLoadAsync(new LanguageServiceProjectSnapshot(project, "C#", [file], [library], [], [], null, null, "net11.0"), token);
			await protocol.TextDocumentDidChangeAsync(document, text, token);

			var definition = await protocol.TextDocumentDefinitionAsync(document, text.LastIndexOf("Target", StringComparison.Ordinal), token);
			Assert.NotEmpty(definition.Value);
			Assert.Equal(1, starter.Started);
			string[] files = [file, library, Path.ChangeExtension(library, ".xml"), Path.Combine(Path.GetDirectoryName(file)!, ".editorconfig")];
			Assert.Equal(files, ((Connection)starter.Last!).Files.Take(files.Length));
			Assert.Equal(((Connection)starter.Last!).Files.Distinct(), ((Connection)starter.Last!).Files); // The project went once.

			// The next request brings a new host, which gets the project and the text again.
			starter.Last!.Kill();
			await starter.Last.Exited.WaitAsync(TimeSpan.FromSeconds(10), token);
			definition = await protocol.TextDocumentDefinitionAsync(document, text.LastIndexOf("Target", StringComparison.Ordinal), token);
			Assert.NotEmpty(definition.Value);
			Assert.Equal(2, starter.Started);
			Assert.Equal(files, ((Connection)starter.Last!).Files.Take(files.Length));
		} finally {
			DesignerHostProcessClient.DefaultStarter = before;
		}
	}

	/// <summary>Each project goes to a new host once, so the host itself must link one that came before what it refers to.</summary>
	[Fact]
	public async Task A_project_that_starts_the_host_is_linked_to_one_that_comes_later()
	{
		var token = TestContext.Current.CancellationToken;
		string name = "in-process-" + Guid.NewGuid().ToString("N");
		string folder = Directory.CreateTempSubdirectory("od-order-").FullName;
		var before = DesignerHostProcessClient.DefaultStarter;
		DesignerHostProcessClient.DefaultStarter = new InProcessStarter(name);
		try {
			string app = Path.Combine(folder, "App.cs"), library = Path.Combine(folder, "Library.cs");
			const string text = "class App { Library library; }";
			File.WriteAllText(app, text);
			File.WriteAllText(library, "public class Library { }");
			LanguageServiceProjectSnapshot Project(string file, params string[] references) =>
				new(Path.ChangeExtension(file, ".csproj"), "C#", [file], [], references, [], null, null, "net11.0");
			using var transport = new RecoveringRoslynTransport(() => new RoslynHostProcessTransport(name, TimeSpan.FromSeconds(60)));
			var protocol = new RemoteRoslynLanguageProtocol(transport);
			await protocol.RoslynProjectLoadAsync(Project(app, Path.ChangeExtension(library, ".csproj")), token);
			await protocol.RoslynProjectLoadAsync(Project(library), token);

			var definition = await protocol.TextDocumentDefinitionAsync(new TextDocumentIdentifier(app, "net11.0"), text.IndexOf("Library", StringComparison.Ordinal), token);
			Assert.Equal(DocumentReadiness.Ready, definition.Readiness);
			Assert.Equal(library, Assert.Single(definition.Value).FileName);
		} finally {
			DesignerHostProcessClient.DefaultStarter = before;
			Directory.Delete(folder, true);
		}
	}
}
