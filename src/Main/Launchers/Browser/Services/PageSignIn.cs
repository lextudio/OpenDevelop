using System.Runtime.InteropServices.JavaScript;
using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers.Browser;

/// <summary>The page's sign-in at GitHub (Page/wwwroot/sign-in.js), which Git uses too.</summary>
sealed partial class PageSignIn : IGitHubSignIn
{
	[JSImport("globalThis.shell.gitHub.listen")]
	private static partial void Listen([JSMarshalAs<JSType.Function>] Action changed);

	/// <returns>Two lines: the address of the programming interface and that of the page where the app is installed.</returns>
	[JSImport("globalThis.shell.gitHub.addresses")]
	private static partial Task<string> Addresses();

	[JSImport("globalThis.shell.gitHub.token")]
	private static partial string Token();

	[JSImport("globalThis.shell.gitHub.signIn")]
	private static partial Task<bool> SignIn();

	[JSImport("globalThis.shell.gitHub.signOut")]
	private static partial void EndSignIn();

	bool isKnown;

	public PageSignIn() => Listen(() => Changed?.Invoke(this, EventArgs.Empty));

	public event EventHandler? Changed;

	public bool ServesGit => true;

	public string ApiAddress { get; private set; } = "https://api.github.com/";

	public string AccessAddress { get; private set; } = "https://github.com/apps/opendevelop-web/installations/new";

	public async Task<string?> GetTokenAsync(CancellationToken cancellationToken)
	{
		if (Token() is not { Length: > 0 } token)
			return null;
		if (!isKnown) {
			string[] addresses = (await Call(Addresses)).Split('\n');
			if (addresses is [{ Length: > 0 } api, ..])
				ApiAddress = api;
			if (addresses is [_, { Length: > 0 } access])
				AccessAddress = access;
			isKnown = true;
		}
		return token;
	}

	public Task<bool> SignInAsync(CancellationToken cancellationToken) => Call(SignIn);

	public void SignOut() => EndSignIn();

	static async Task<T> Call<T>(Func<Task<T>> function)
	{
		try {
			return await function();
		} catch (JSException e) {
			throw new InvalidOperationException(e.Message);
		}
	}
}
