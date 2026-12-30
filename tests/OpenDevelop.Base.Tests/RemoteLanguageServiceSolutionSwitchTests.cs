using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Switching solutions while the previous solution's project push is still running. The close used to be queued only after
/// that push finished, so the next solution's open documents had already been sent and were requesting outlines when the late
/// close disposed the Roslyn host under them and cleared their buffers (a freshly opened file kept no foldings: CI's
/// WorkbenchTests.SolutionExplorerFixture_TreeFileAndProjectBrowserChecks on Linux x64, reproduced on macOS by opening
/// OpenDevelop.Mvp.slnx and switching to SolutionExplorerFixture one second later). The close is now queued at once
/// (CSharpLanguageServiceHost.OnSolutionClosed), and the old push's loads that were not queued yet are refused by
/// the workspace epoch instead of landing in the next solution's workspace.
///
/// These tests drive the real RemoteLanguageService, RemoteRoslynLanguageProtocol and RecoveringRoslynTransport in the order the
/// command produces, against hosts that record what reached them.
/// </summary>
public class RemoteLanguageServiceSolutionSwitchTests
{
	sealed class Host : IRecoveringRoslynHost
	{
		public readonly List<(string Method, object Arguments)> Calls = new();
		public Func<string, object?>? Answer;
		public bool Disposed { get; private set; }
		public bool IsAlive => !Disposed;
		public Task EnsureStartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<T> InvokeAsync<T>(string method, object arguments, CancellationToken cancellationToken)
		{
			lock (Calls)
				Calls.Add((method, arguments));
			return Task.FromResult(Answer?.Invoke(method) is T answer ? answer : default!);
		}
		public void Dispose() => Disposed = true;

		public IEnumerable<string> LoadedProjects()
		{
			lock (Calls)
				return Calls.SelectMany(call => call.Arguments switch {
					RemoteRoslynLanguageProtocol.ProjectUpdate single => new[] { single.snapshot.ProjectFileName },
					RemoteRoslynLanguageProtocol.ProjectsUpdate batch => batch.snapshots.Select(s => s.ProjectFileName),
					_ => Array.Empty<string>(),
				}).ToList();
		}

		public IEnumerable<string> ChangedDocuments()
		{
			lock (Calls)
				return Calls.Where(call => call.Method == RoslynProtocolMethods.DidChange)
					.Select(call => ((RemoteRoslynLanguageProtocol.DocumentUpdate)call.Arguments).document.Uri).ToList();
		}
	}

	sealed class Fixture : IDisposable
	{
		public readonly List<Host> Hosts = new();
		public readonly RemoteLanguageService Service;
		readonly RecoveringRoslynTransport transport;

		public Fixture()
		{
			transport = new RecoveringRoslynTransport(() => { var host = new Host(); lock (Hosts) Hosts.Add(host); return host; });
			Service = new RemoteLanguageService(new RemoteRoslynLanguageProtocol(transport), (_, _) => Task.CompletedTask);
		}

		public void Dispose()
		{
			Service.Dispose();
			transport.Dispose();
		}
	}

	static LanguageServiceProjectSnapshot Project(string name) => new(
		"/tmp/" + name + ".csproj", "C#", Array.Empty<string>(), Array.Empty<string>(),
		Array.Empty<string>(), Array.Empty<string>(), null, null);

	static readonly DocumentId NextDocument = new("/tmp/Next/Program.cs");

	[Fact]
	public async Task ALoadForTheCurrentEpochIsQueued()
	{
		using var fixture = new Fixture();
		var token = TestContext.Current.CancellationToken;

		Assert.True(await fixture.Service.TryLoadProjectsAsync(new[] { Project("Old") }, fixture.Service.WorkspaceEpoch, token));

		Assert.Contains("/tmp/Old.csproj", fixture.Hosts.Single().LoadedProjects());
	}

	[Fact]
	public async Task ALoadRecordedBeforeACloseIsRefusedAfterIt()
	{
		using var fixture = new Fixture();
		var token = TestContext.Current.CancellationToken;
		var oldEpoch = fixture.Service.WorkspaceEpoch;

		await fixture.Service.CloseSolutionAsync(token);

		Assert.NotEqual(oldEpoch, fixture.Service.WorkspaceEpoch);
		Assert.False(await fixture.Service.TryLoadProjectsAsync(new[] { Project("Old") }, oldEpoch, token));
		Assert.DoesNotContain(fixture.Hosts, host => host.LoadedProjects().Contains("/tmp/Old.csproj"));
	}

	[Fact]
	public async Task ClosingAtOnceKeepsTheNextSolutionsDocumentAndKeepsOldLoadsOut()
	{
		using var fixture = new Fixture();
		var token = TestContext.Current.CancellationToken;
		var service = fixture.Service;

		// The previous solution's push has queued one chunk and is still building the rest.
		var oldEpoch = service.WorkspaceEpoch;
		Assert.True(await service.TryLoadProjectsAsync(new[] { Project("Old1") }, oldEpoch, token));
		var oldHost = fixture.Hosts.Single();

		// The solution switches: the close is queued at once, then the next solution's document is opened.
		var closing = service.CloseSolutionAsync(token);
		await service.UpsertDocumentAsync(NextDocument, "class Program { void Main() { } }", token);
		await closing;

		// The old push reaches its next chunk only now. Its epoch is stale, so nothing is sent.
		Assert.False(await service.TryLoadProjectsAsync(new[] { Project("Old2") }, oldEpoch, token));

		Assert.True(oldHost.Disposed, "the close must end the previous host's lifetime");
		var nextHost = fixture.Hosts.Last();
		Assert.NotSame(oldHost, nextHost);
		Assert.DoesNotContain("/tmp/Old2.csproj", fixture.Hosts.SelectMany(host => host.LoadedProjects()));
		Assert.DoesNotContain("/tmp/Old1.csproj", nextHost.LoadedProjects());
		Assert.Contains(NextDocument.FileName, nextHost.ChangedDocuments());
		Assert.False(nextHost.Disposed, "nothing may dispose the host the next solution's document is using");

		// The document's buffer survived the switch, so an edit still reaches the host. (A late close clears it, and
		// OnTextChanged then drops every edit of the file.)
		var before = nextHost.ChangedDocuments().Count();
		service.OnTextChanged(NextDocument, new TextChange(new TextSpan(new TextPosition(1, 1), new TextPosition(1, 1)), "// edited\n"));
		await WaitUntilAsync(() => nextHost.ChangedDocuments().Count() > before, token);
	}

	[Fact]
	public async Task ACloseDiscardsEveryBufferSoItMustPrecedeTheNextSolutionsDocuments()
	{
		// The contract the command relies on: CloseSolutionAsync is not scoped to a solution, it drops every buffer queued
		// before it. A close that arrives after the next solution's document (as the deferred close did) loses that document.
		using var fixture = new Fixture();
		var token = TestContext.Current.CancellationToken;
		var service = fixture.Service;
		await service.UpsertDocumentAsync(NextDocument, "class Program { }", token);

		await service.CloseSolutionAsync(token);

		var hosts = fixture.Hosts.Count;
		service.OnTextChanged(NextDocument, new TextChange(new TextSpan(new TextPosition(1, 1), new TextPosition(1, 1)), "// edited\n"));
		await Task.Delay(200, token);
		Assert.Equal(hosts, fixture.Hosts.Count);
		Assert.DoesNotContain(fixture.Hosts.Skip(1), host => host.ChangedDocuments().Any());
	}

	static readonly LensDocumentResult OneCount = new(DocumentReadiness.Ready, new[] {
		new LensAnchorResult("a", new TextSpan(new TextPosition(3, 5), new TextPosition(3, 8)), "a", null, SymbolOverridability.None, 4, -1, -1) });

	static List<object> LensRequests(Fixture fixture) => fixture.Hosts.SelectMany(host => { lock (host.Calls)
		return host.Calls.Where(call => call.Method == RoslynProtocolMethods.LensDocument).Select(call => call.Arguments).ToList(); }).ToList();

	[Fact]
	public async Task TheCountsOfAFileWaitUntilTheSolutionsProjectsAreLoaded()
	{
		using var fixture = new Fixture();
		var token = TestContext.Current.CancellationToken;
		var service = fixture.Service;
		var document = new DocumentId(NextDocument.FileName, "net11.0");
		await service.UpsertDocumentAsync(document, "class Program { }", token);
		fixture.Hosts.Single().Answer = method => method == RoslynProtocolMethods.LensDocument ? OneCount : null;
		var projectsQueued = new TaskCompletionSource();
		service.BeginSolutionLoad(projectsQueued.Task);

		using var closedView = new CancellationTokenSource();
		var closed = service.GetLensDocumentAsync(document, closedView.Token);
		var counts = service.GetLensDocumentAsync(document, token);
		await Task.Delay(200, token);
		Assert.False(counts.IsCompleted);
		closedView.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => closed);
		Assert.Empty(LensRequests(fixture));

		projectsQueued.SetResult();
		var anchor = Assert.Single((await counts).Anchors);
		Assert.Equal(new TextPosition(3, 5), anchor.Range.Start);
		Assert.Equal(4, anchor.ReferenceCount);
		var request = Assert.Single(LensRequests(fixture));
		var identifier = Assert.IsType<TextDocumentIdentifier>(request.GetType().GetProperty("document")!.GetValue(request));
		Assert.Equal(document.FileName, identifier.Uri);
		Assert.Equal("net11.0", identifier.TargetFramework);
	}

	static bool AskedForReferences(Fixture fixture) =>
		fixture.Hosts.Any(host => { lock (host.Calls) return host.Calls.Any(call => call.Method == RoslynProtocolMethods.References); });

	static async Task IgnoreRecordingHostAnswerAsync(Task query)
	{
		// The recording host answers every request with default, which the service cannot unwrap; only the request matters.
		try { await query; } catch (NullReferenceException) { }
	}

	[Fact]
	public async Task FindReferencesWaitsUntilTheSolutionsProjectsAreLoaded()
	{
		// Until the solution push has loaded every project, the workspace holds only the open documents' projects, and a
		// reference from a project still on its way was silently missing (AddInTests.FindReferences_AcrossProjectsOfOneSolution).
		using var fixture = new Fixture();
		var token = TestContext.Current.CancellationToken;
		var service = fixture.Service;
		await service.UpsertDocumentAsync(NextDocument, "class Program { }", token);
		var projectsQueued = new TaskCompletionSource();
		service.BeginSolutionLoad(projectsQueued.Task);

		var references = service.FindReferencesAsync(NextDocument, 6, token);
		await Task.Delay(200, token);
		Assert.False(references.IsCompleted);
		Assert.False(AskedForReferences(fixture), "the references request went out before the solution's projects were loaded");

		projectsQueued.SetResult();
		await IgnoreRecordingHostAnswerAsync(references);
		Assert.True(AskedForReferences(fixture));
	}

	[Fact]
	public async Task ClosingTheSolutionReleasesQueriesWaitingForItsProjects()
	{
		using var fixture = new Fixture();
		var token = TestContext.Current.CancellationToken;
		var service = fixture.Service;
		service.BeginSolutionLoad(new TaskCompletionSource().Task);
		await service.CloseSolutionAsync(token);
		await service.UpsertDocumentAsync(NextDocument, "class Program { }", token);

		await IgnoreRecordingHostAnswerAsync(service.FindReferencesAsync(NextDocument, 6, token).WaitAsync(TimeSpan.FromSeconds(5), token));
		Assert.True(AskedForReferences(fixture));
	}

	[Fact]
	public async Task AWaitingSolutionQueryHonoursItsCancellation()
	{
		using var fixture = new Fixture();
		var service = fixture.Service;
		service.BeginSolutionLoad(new TaskCompletionSource().Task);
		using var cancellation = new CancellationTokenSource();

		var references = service.FindReferencesAsync(NextDocument, 6, cancellation.Token);
		await cancellation.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => references);
		Assert.False(AskedForReferences(fixture));
	}

	[Theory]
	[InlineData(false, DocumentReadiness.Loading, 0)]
	[InlineData(false, DocumentReadiness.Ready, 1)]
	[InlineData(true, DocumentReadiness.Loading, 1)] // Its project never comes, or lacks a reference.
	public async Task ErrorsOfAFileAreKeptBackWhileItsProjectIsOnItsWay(bool projectsLoaded, DocumentReadiness readiness, int expected)
	{
		// Without its project's global usings, every Console in a console program was underlined until the project was loaded.
		using var fixture = new Fixture();
		var token = TestContext.Current.CancellationToken;
		var service = fixture.Service;
		await service.UpsertDocumentAsync(NextDocument, "Console.WriteLine();", token);
		var start = new TextPosition(1, 1);
		IReadOnlyList<LanguageDiagnostic> errors = new[] {
			new LanguageDiagnostic("CS0103", "The name 'Console' does not exist", DiagnosticSeverity.Error, new TextSpan(start, new TextPosition(1, 8)))
		};
		fixture.Hosts.Last().Answer = method => method == RoslynProtocolMethods.Diagnostics
			? new ProtocolResult<IReadOnlyList<LanguageDiagnostic>>(errors, readiness) : null;
		var projectsQueued = new TaskCompletionSource();
		service.BeginSolutionLoad(projectsQueued.Task);
		if (projectsLoaded)
			projectsQueued.SetResult();

		Assert.Equal(expected, (await service.GetDiagnosticsAsync(NextDocument, token)).Count);
	}

	static async Task WaitUntilAsync(Func<bool> condition, CancellationToken token)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
		while (!condition()) {
			Assert.True(DateTime.UtcNow < deadline, "timed out");
			await Task.Delay(20, token);
		}
	}
}
