#nullable enable
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using Xceed.Wpf.Toolkit.Core;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>
	/// Leads the user through signing in with Xcode. Xcode offers no way to do that for the user, so the window follows the accounts of
	/// Xcode, and Finish works only once a team was added there.
	/// </summary>
	public sealed partial class SignInXcodeWindow : Window
	{
		IReadOnlyList<IosSigningTeam>? before;
		IosSigningTeam? team;

		SignInXcodeWindow()
		{
			InitializeComponent();
			checkResult.Text = Text("Xcode.Check.Waiting");
			SigningTeamsWatcher.Follow(this, Show, () => team == null);
		}

		/// <returns>The team that was added; null when the user cancelled.</returns>
		public static IosSigningTeam? Ask(Window? owner)
		{
			var window = new SignInXcodeWindow { Owner = owner ?? AddSigningTeamWindow.OwnerOf() };
			return window.ShowDialog() == true ? window.team : null;
		}

		static string Text(string name) => StringParser.Parse("${res:Debugger.IosSigning." + name + "}");

		void Show(IReadOnlyList<IosSigningTeam> teams)
		{
			before ??= teams;
			var added = teams.Where(other => before.All(known => known.Id != other.Id)).ToList();
			// An account of a company brings its free team too
			team = added.FirstOrDefault(other => !other.IsFree) ?? added.FirstOrDefault();
			checkPage.CanFinish = team != null;
			checkProgress.Visibility = team != null ? Visibility.Collapsed : Visibility.Visible;
			checkResult.Text = team != null ? string.Format(Text("Xcode.Check.Found"), string.Join(", ", added.Select(other => new TeamChoice(other)))) : Text("Xcode.Check.Waiting");
			checkHint.Text = team != null ? string.Empty
				: before.Count == 0 ? Text("Personal.None")
				: string.Format(Text("Xcode.Check.Others"), string.Join(", ", before.Select(other => new TeamChoice(other))));
		}

		void OpenXcode(object sender, RoutedEventArgs e)
		{
			try {
				Process.Start("/usr/bin/open", new[] { "-a", "Xcode" })?.Dispose();
			} catch (System.ComponentModel.Win32Exception ex) {
				SD.MessageService.ShowError(ex.Message);
			}
		}

		void OnFinish(object sender, CancelRoutedEventArgs e) => DialogResult = true;
	}
}
