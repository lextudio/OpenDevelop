using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.GitHubAddIn.Services;
using ICSharpCode.GitHubAddIn.Views;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.GitHubAddIn;

/// <summary>The sign-in of a desktop: the user enters a code at GitHub, in the browser.</summary>
sealed class DeviceSignIn : IGitHubSignIn
{
	/// <summary>Of the GitHub App "OpenDevelop Desktop", which only reads: Git signs in by itself to push. Not a secret.</summary>
	const string ClientId = "Iv23li6ipkEQTr3QhlMd";

	readonly DeviceFlow flow;
	readonly TokenKeeper keeper;

	public DeviceSignIn(HttpClient client)
	{
		flow = new DeviceFlow(client, ClientId, new Uri("https://github.com/"));
		keeper = new TokenKeeper(SystemSecretStore.Current, flow);
	}

	public event EventHandler? Changed;

	public Task<string?> GetTokenAsync(CancellationToken cancellationToken) => keeper.GetTokenAsync(cancellationToken);

	public async Task<bool> SignInAsync(CancellationToken cancellationToken)
	{
		var code = await flow.StartAsync(cancellationToken).ConfigureAwait(false);
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		var tokens = await SD.MainThread.InvokeAsync(() => SignInWindow.Ask(code, flow.WaitAsync(code, cancellation.Token), cancellation)).ConfigureAwait(false);
		if (tokens == null)
			return false;
		await keeper.KeepAsync(tokens).ConfigureAwait(false);
		Changed?.Invoke(this, EventArgs.Empty);
		return true;
	}

	public void SignOut() => SignOutAsync().FireAndForget();

	async Task SignOutAsync()
	{
		await Task.Run(() => keeper.KeepAsync(null)).ConfigureAwait(false);
		LoggingService.Info("Signed out of GitHub.");
	}
}
