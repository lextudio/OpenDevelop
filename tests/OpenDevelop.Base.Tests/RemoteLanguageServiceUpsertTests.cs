using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Every editor feature (diagnostics, semantic tokens, OpenLens, links, folding) sends the document's whole text
/// before its own request. One key in a 39 KB file sent that text ten times (doc/technotes/avalonedit-performance.md).
/// A text the host has already answered for must not be sent again, and a text the host may have lost must be.
/// </summary>
public class RemoteLanguageServiceUpsertTests
{
	sealed class Host : IRecoveringRoslynHost
	{
		public readonly List<string> Methods = new();
		public readonly List<string> Texts = new();
		public Func<Task>? BeforeChange;
		public bool IsAlive => true;
		public Task EnsureStartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
		public async Task<T> InvokeAsync<T>(string method, object arguments, CancellationToken cancellationToken)
		{
			lock (Methods)
				Methods.Add(method);
			if (method == RoslynProtocolMethods.DocumentStatus)
				return (T)(object)new WorkspaceDocumentInfo(DocumentReadiness.Ready, "/tmp/App.csproj", Array.Empty<string>());
			if (method == RoslynProtocolMethods.DocumentSymbol)
				return (T)(object)new ProtocolResult<IReadOnlyList<DocumentOutlineNode>>(Array.Empty<DocumentOutlineNode>(), DocumentReadiness.Ready);
			if (arguments is RemoteRoslynLanguageProtocol.DocumentUpdate update) {
				if (BeforeChange != null)
					await BeforeChange().WaitAsync(cancellationToken);
				lock (Methods)
					Texts.Add(update.text);
			}
			return default!;
		}
		public void Dispose() { }
		public int Changes { get { lock (Methods) return Methods.Count(method => method == RoslynProtocolMethods.DidChange); } }
	}

	static readonly DocumentId Document = new("/tmp/App/Program.cs");

	static LanguageServiceProjectSnapshot Project() => new(
		"/tmp/App.csproj", "C#", new[] { Document.FileName }, Array.Empty<string>(),
		Array.Empty<string>(), Array.Empty<string>(), null, null);

	static (RemoteLanguageService Service, Host Host, RecoveringRoslynTransport Transport) Create()
	{
		var host = new Host();
		var transport = new RecoveringRoslynTransport(() => host);
		return (new RemoteLanguageService(new RemoteRoslynLanguageProtocol(transport), (_, _) => Task.CompletedTask), host, transport);
	}

	[Fact]
	public async Task The_same_text_is_sent_once()
	{
		var (service, host, transport) = Create();
		using var _ = transport;
		using var __ = service;
		var token = TestContext.Current.CancellationToken;

		await service.UpsertDocumentAsync(Document, "class A { }", token);
		Assert.Equal(1, host.Changes);
		long revision = service.GetWorkspaceRevision();
		await service.UpsertDocumentAsync(Document, new string("class A { }".ToCharArray()), token);
		await service.UpsertDocumentAsync(Document, "class A { }", token);

		Assert.Equal(1, host.Changes);
		Assert.Equal(revision, service.GetWorkspaceRevision());
		Assert.Equal(DocumentReadiness.Ready, service.GetDocumentReadiness(Document));
	}

	[Fact]
	public async Task A_changed_text_and_a_change_back_are_both_sent()
	{
		var (service, host, transport) = Create();
		using var _ = transport;
		using var __ = service;
		var token = TestContext.Current.CancellationToken;

		await service.UpsertDocumentAsync(Document, "class A { }", token);
		int sent = host.Changes;
		await service.UpsertDocumentAsync(Document, "class B { }", token);
		await service.UpsertDocumentAsync(Document, "class A { }", token);

		Assert.Equal(sent + 2, host.Changes);
	}

	[Fact]
	public async Task A_project_load_restores_the_text_once()
	{
		var (service, host, transport) = Create();
		using var _ = transport;
		using var __ = service;
		var token = TestContext.Current.CancellationToken;

		await service.UpsertDocumentAsync(Document, "class A { }", token);
		int sent = host.Changes;
		// The load makes the host read the file from disk; the service restores the buffer itself.
		Assert.True(await service.TryLoadProjectsAsync(new[] { Project() }, service.WorkspaceEpoch, token));
		int afterLoad = host.Changes;
		await service.UpsertDocumentAsync(Document, "class A { }", token);

		Assert.Equal(sent + 1, afterLoad);
		Assert.Equal(afterLoad, host.Changes);
	}

	[Fact]
	public async Task The_text_is_sent_again_after_the_solution_closed()
	{
		var (service, host, transport) = Create();
		using var _ = transport;
		using var __ = service;
		var token = TestContext.Current.CancellationToken;

		await service.UpsertDocumentAsync(Document, "class A { }", token);
		int sent = host.Changes;
		await service.CloseSolutionAsync(token);
		await service.UpsertDocumentAsync(Document, "class A { }", token);

		Assert.True(host.Changes > sent);
	}

	[Fact]
	public async Task Another_target_framework_of_the_same_file_gets_its_own_send()
	{
		var (service, host, transport) = Create();
		using var _ = transport;
		using var __ = service;
		var token = TestContext.Current.CancellationToken;

		await service.UpsertDocumentAsync(Document, "class A { }", token);
		int sent = host.Changes;
		await service.UpsertDocumentAsync(new DocumentId(Document.FileName, "net8.0"), "class A { }", token);

		Assert.Equal(sent + 1, host.Changes);
	}

	[Fact]
	public async Task Giving_up_a_request_takes_nothing_from_the_others_waiting_for_the_same_text()
	{
		// The highlighting gives up its older request when the projects are loaded. Its text update was cancelled with it,
		// and the foldings and the navigation bar, which waited for that update, stayed empty until the next edit.
		var (service, host, transport) = Create();
		using var _ = transport;
		using var __ = service;
		var token = TestContext.Current.CancellationToken;
		await service.UpsertDocumentAsync(Document, "class A { }", token);
		var sending = new TaskCompletionSource();
		host.BeforeChange = () => sending.Task;
		using var highlighting = new CancellationTokenSource();

		var given = service.UpsertDocumentAsync(Document, "class B { }", highlighting.Token);
		var outline = service.GetDocumentOutlineAsync(Document, token);
		await highlighting.CancelAsync();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => given);
		Assert.False(outline.IsCompleted);
		sending.SetResult();
		Assert.Empty(await outline.WaitAsync(TimeSpan.FromSeconds(5), token));
		Assert.Equal("class B { }", host.Texts[^1]);
	}

	[Fact]
	public async Task A_request_is_made_although_the_update_before_it_failed()
	{
		var (service, host, transport) = Create();
		using var _ = transport;
		using var __ = service;
		var token = TestContext.Current.CancellationToken;
		await service.UpsertDocumentAsync(Document, "class A { }", token);
		host.BeforeChange = () => Task.FromException(new IOException("The designer host is not running."));
		await Assert.ThrowsAsync<IOException>(() => service.UpsertDocumentAsync(Document, "class B { }", token));
		host.BeforeChange = null;

		Assert.Empty(await service.GetDocumentOutlineAsync(Document, token));

		Assert.Equal("class B { }", host.Texts[^1]); // Replayed into the next host.
	}

	[Fact]
	public async Task Texts_that_are_old_before_their_turn_are_not_sent()
	{
		var (service, host, transport) = Create();
		using var _ = transport;
		using var __ = service;
		var token = TestContext.Current.CancellationToken;
		await service.UpsertDocumentAsync(Document, "class A { }", token);
		var sending = new TaskCompletionSource();
		host.BeforeChange = () => sending.Task;
		var first = service.UpsertDocumentAsync(Document, "class B { }", token);
		var second = service.UpsertDocumentAsync(Document, "class C { }", token);
		var third = service.UpsertDocumentAsync(Document, "class D { }", token);
		host.Texts.Clear();

		sending.SetResult();
		await Task.WhenAll(first, second, third);

		Assert.Equal(new[] { "class B { }", "class D { }" }, host.Texts);
	}
}
