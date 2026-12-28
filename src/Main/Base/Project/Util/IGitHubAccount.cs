#nullable enable
using System;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// Who has signed in at GitHub, for other add-ins: <c>SD.GetService&lt;IGitHubAccount&gt;()</c>. The GitHub add-in registers it when the
/// program starts; without that add-in there is none.
/// </summary>
/// <remarks>For the main thread, where the event comes too. It gives no access to GitHub: the token stays with <see cref="IGitHubSignIn"/>.</remarks>
public interface IGitHubAccount
{
	/// <summary>The name of the account, or null when nobody has signed in. Just after the start it is not known yet.</summary>
	string? Login { get; }

	/// <summary>The name that the user shows at GitHub, or else <see cref="Login"/>.</summary>
	string? DisplayName { get; }

	/// <summary>Asks the user to sign in, and tells them about a problem.</summary>
	/// <returns>Whether somebody has signed in.</returns>
	Task<bool> SignInAsync();

	/// <summary>Somebody has signed in or out, or their data has arrived.</summary>
	event EventHandler? Changed;
}
