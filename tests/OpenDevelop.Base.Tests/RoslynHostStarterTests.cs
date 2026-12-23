using System;
using System.IO;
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

	sealed class Connection(Stream stream, Task running) : IDesignerHostConnection
	{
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
			const string text = "class RoundTrip { void Target() { } void Caller() { Target(); } }";
			var document = new TextDocumentIdentifier(file, "net11.0");
			await protocol.RoslynProjectLoadAsync(new LanguageServiceProjectSnapshot(project, "C#", [file], [], [], [], null, null, "net11.0"), token);
			await protocol.TextDocumentDidChangeAsync(document, text, token);

			var definition = await protocol.TextDocumentDefinitionAsync(document, text.LastIndexOf("Target", StringComparison.Ordinal), token);
			Assert.NotEmpty(definition.Value);
			Assert.Equal(1, starter.Started);

			// The next request brings a new host, which gets the project and the text again.
			starter.Last!.Kill();
			await starter.Last.Exited.WaitAsync(TimeSpan.FromSeconds(10), token);
			definition = await protocol.TextDocumentDefinitionAsync(document, text.LastIndexOf("Target", StringComparison.Ordinal), token);
			Assert.NotEmpty(definition.Value);
			Assert.Equal(2, starter.Started);
		} finally {
			DesignerHostProcessClient.DefaultStarter = before;
		}
	}
}
