using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Controls;
using ICSharpCode.GitHubAddIn.Views;
using ICSharpCode.SharpDevelop;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.GitHubAddIn;

/// <summary>The od.github.* actions that the tests drive.</summary>
public static class GitHubDevFlowActions
{
	static readonly object success = new { success = true };

	static Task<string> OnDialogAsync(System.Func<OpenRepositoryWindow, object> action) => SD.MainThread.InvokeAsync(() => JsonSerializer.Serialize(
		OpenRepositoryWindow.Current is { } window ? action(window) : new { success = false, error = "The dialog is not open." }));

	[DevFlowAction("od.github.account", Description = "Who has signed in at GitHub, and the entries of the account's menu")]
	public static Task<string> AccountAsync() => SD.MainThread.InvokeAsync(() => {
		var account = GitHubAccount.Current;
		return JsonSerializer.Serialize(new {
			login = account.Account?.Login, name = account.Account?.DisplayName, hasPicture = account.Picture != null, isSigningIn = account.IsSigningIn,
			menu = account.Account == null ? [] : AccountButton.CreateMenu().Items.OfType<MenuItem>().Select(item => item.Header as string ?? "").ToArray(),
		});
	});

	[DevFlowAction("od.github.sign-in", Description = "What the sign-in button does; does not wait for the user")]
	public static Task<string> SignInAsync() => SD.MainThread.InvokeAsync(() => {
		GitHubAccount.Current.SignInAsync().FireAndForget();
		return JsonSerializer.Serialize(success);
	});

	[DevFlowAction("od.github.sign-out", Description = "Sign out of GitHub")]
	public static Task<string> SignOutAsync() => SD.MainThread.InvokeAsync(() => {
		GitHubAccount.Current.SignOut();
		return JsonSerializer.Serialize(success);
	});

	[DevFlowAction("od.github.open-dialog", Description = "Show the dialog Open GitHub Repository, without waiting for its end")]
	public static Task<string> OpenDialogAsync() => SD.MainThread.InvokeAsync(() => {
		SD.Workbench.MainWindow.Dispatcher.BeginInvoke(OpenRepositoryWindow.Ask);
		return JsonSerializer.Serialize(success);
	});

	[DevFlowAction("od.github.dialog", Description = "What the dialog Open GitHub Repository shows")]
	public static Task<string> DialogAsync() => OnDialogAsync(window => window.Describe());

	[DevFlowAction("od.github.dialog-choose", Description = "Search the list of the dialog, and enter the address of a repository if one is given")]
	public static Task<string> ChooseAsync(string search, string address) => OnDialogAsync(window => {
		window.Choose(search, address);
		return window.Describe();
	});

	[DevFlowAction("od.github.dialog-accept", Description = "Clone or open what is chosen in the dialog")]
	public static Task<string> AcceptAsync() => OnDialogAsync(window => {
		window.Accept();
		return success;
	});
}
