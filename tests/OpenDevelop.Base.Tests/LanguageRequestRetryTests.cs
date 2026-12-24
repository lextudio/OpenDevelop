using ICSharpCode.SharpDevelop.LanguageServices;
using StreamJsonRpc;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Foldings, navigation bar and icon bar ask once per text, so a request lost with the language host must be made again.</summary>
public class LanguageRequestRetryTests
{
	int requests;
	readonly List<double> delays = new();
	readonly List<Exception> failures = new();

	Task RunAsync(Func<int, Exception?> answer, Func<bool>? isWanted = null) => LanguageRequestRetry.RunAsync(
		() => answer(++requests) is { } error ? Task.FromException(error) : Task.CompletedTask,
		isWanted ?? (() => true), failures.Add, delay => { delays.Add(delay.TotalSeconds); return Task.CompletedTask; });

	[Fact]
	public async Task ARequestLostWithItsHostIsMadeAgainUntilItIsAnswered()
	{
		await RunAsync(request => request switch {
			1 => new IOException("The designer host ended before it completed 'textDocument/documentSymbol'."),
			2 => new OperationCanceledException(),
			_ => null
		});

		Assert.Equal(3, requests);
		Assert.Equal(new double[] { 1, 2 }, delays);
		Assert.Equal(2, failures.Count);
	}

	[Fact]
	public async Task AnAnsweredRequestIsMadeOnce()
	{
		await RunAsync(_ => null);
		Assert.Equal(1, requests);
		Assert.Empty(delays);
	}

	[Fact]
	public async Task AnErrorOfTheServiceItselfIsNotAskedForAgain()
	{
		await RunAsync(_ => new RemoteInvocationException("no such document", 0, errorData: null));
		Assert.IsType<RemoteInvocationException>(Assert.Single(failures));
		Assert.Equal(1, requests);
	}

	[Fact]
	public async Task NothingIsAskedForAnEditorThatIsClosedOrShowsAnotherFile()
	{
		await RunAsync(_ => new IOException(), () => false);
		Assert.Equal(1, requests);
	}

	[Fact]
	public async Task AHostThatNeverComesIsGivenUp()
	{
		await RunAsync(_ => new IOException());
		Assert.Equal(5, requests);
		Assert.Equal(new double[] { 1, 2, 4, 8 }, delays);
	}
}
