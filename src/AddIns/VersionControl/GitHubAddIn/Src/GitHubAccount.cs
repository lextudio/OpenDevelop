using System;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.Core;
using ICSharpCode.GitHubAddIn.Services;
using ICSharpCode.GitHubAddIn.Views;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.GitHubAddIn;

/// <summary>Who has signed in at GitHub. For the main thread, where its events come too.</summary>
public sealed class GitHubAccount : IGitHubAccount
{
	static GitHubAccount? current;

	public static GitHubAccount Current => current ??= new(SD.GetService<IGitHubSignIn>());

	static readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(30) };

	int refreshes;

	GitHubAccount(IGitHubSignIn? signIn)
	{
		SignInService = signIn ?? new DeviceSignIn(client);
		Api = new GitHubApi(client, () => new Uri(SignInService.ApiAddress), SignInService.GetTokenAsync);
		SignInService.Changed += (_, _) => SD.MainThread.InvokeAsyncAndForget(() => RefreshAsync().FireAndForget());
	}

	public IGitHubSignIn SignInService { get; }

	public GitHubApi Api { get; }

	/// <summary>Null: nobody has signed in.</summary>
	public Account? Account { get; private set; }

	public string? Login => Account?.Login;

	public string? DisplayName => Account?.DisplayName;

	public ImageSource? Picture { get; private set; }

	/// <summary>A question to the user or to GitHub is open.</summary>
	public bool IsSigningIn { get; private set; }

	/// <summary>Any of the properties.</summary>
	public event EventHandler? Changed;

	/// <summary>Asks GitHub whose token it is, if there is one. Tells no problems: without an answer nobody counts as signed in.</summary>
	/// <returns>Whether somebody has signed in.</returns>
	public async Task<bool> RefreshAsync()
	{
		int refresh = ++refreshes;
		Account? account = null;
		ImageSource? picture = null;
		try {
			// The store for secrets may take its time, or ask the user.
			if (await Task.Run(() => SignInService.GetTokenAsync(CancellationToken.None)) != null)
				account = await Api.GetAccountAsync(CancellationToken.None);
		} catch (InvalidOperationException ex) {
			LoggingService.Warn("The account at GitHub is not known: " + ex.Message);
			if (ex is GitHubException { Status: HttpStatusCode.Unauthorized } && refresh == refreshes)
				SignInService.SignOut(); // Revoked by the user, for example.
		}
		if (refresh != refreshes)
			return Account != null; // The later one knows better.
		if (account != Account) {
			(Account, Picture) = (account, null);
			Changed?.Invoke(this, EventArgs.Empty);
		}
		if (account?.AvatarUrl != null && Picture == null) {
			picture = await LoadPictureAsync(account.AvatarUrl);
			if (refresh == refreshes && picture != null) {
				Picture = picture;
				Changed?.Invoke(this, EventArgs.Empty);
			}
		}
		return Account != null;
	}

	async Task<ImageSource?> LoadPictureAsync(string address)
	{
		try {
			byte[] bytes = await Api.GetPictureAsync(address, CancellationToken.None);
			var image = new BitmapImage();
			image.BeginInit();
			image.CacheOption = BitmapCacheOption.OnLoad;
			image.StreamSource = new MemoryStream(bytes);
			image.EndInit();
			image.Freeze();
			return image;
		} catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException or ArgumentException or FormatException or TaskCanceledException) {
			LoggingService.Warn("The picture of the GitHub account cannot be shown: " + ex.Message); // Its initials can.
			return null;
		}
	}

	/// <summary>Asks the user to sign in, and tells them about a problem.</summary>
	/// <returns>Whether somebody has signed in.</returns>
	public async Task<bool> SignInAsync()
	{
		if (IsSigningIn)
			return false;
		IsSigningIn = true;
		Changed?.Invoke(this, EventArgs.Empty);
		try {
			// The user may have signed in before, when GitHub could not be reached.
			return await RefreshAsync() || await SignInService.SignInAsync(CancellationToken.None) && await RefreshAsync();
		} catch (InvalidOperationException ex) {
			SD.MessageService.ShowError(ex.Message);
			return false;
		} finally {
			IsSigningIn = false;
			Changed?.Invoke(this, EventArgs.Empty);
		}
	}

	public void SignOut()
	{
		refreshes++;
		(Account, Picture) = (null, null);
		SignInService.SignOut();
		Changed?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>Shows a page of GitHub in the browser.</summary>
	public static void OpenPage(string address)
	{
		if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
			return;
		try {
			ShellOpener.Current.OpenLink(uri.AbsoluteUri);
		} catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) {
			SD.MessageService.ShowError(ex.Message);
		}
	}
}
