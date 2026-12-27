#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// The user's sign-in at GitHub. The GitHub add-in has one of its own, which shows a code to enter at GitHub; a host that signs in another
/// way registers one with <c>SD.Services.AddService(typeof(IGitHubSignIn), ...)</c>.
/// </summary>
/// <remarks>The members may be called from any thread.</remarks>
public interface IGitHubSignIn
{
	/// <summary>A token that works now, or null when nobody has signed in. Never asks the user.</summary>
	Task<string?> GetTokenAsync(CancellationToken cancellationToken);

	/// <summary>Asks the user to sign in.</summary>
	/// <returns>False when the user did not want to.</returns>
	/// <exception cref="InvalidOperationException">It failed; the message can be shown to the user.</exception>
	Task<bool> SignInAsync(CancellationToken cancellationToken);

	void SignOut();

	/// <summary>Somebody has signed in or out, on any thread.</summary>
	event EventHandler? Changed;

	/// <summary>Whether the host gives the token to its Git itself. Otherwise the add-in does, when it clones.</summary>
	bool ServesGit => false;

	/// <summary>The page at GitHub where the user chooses the repositories that OpenDevelop may use. Asked after <see cref="GetTokenAsync"/>.</summary>
	string AccessAddress => "https://github.com/apps/opendevelop-desktop/installations/new";

	/// <summary>The address of GitHub's programming interface. Asked after <see cref="GetTokenAsync"/>.</summary>
	string ApiAddress => "https://api.github.com/";
}
