#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ICSharpCode.Core;
using Xceed.Wpf.Toolkit.Core;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>
	/// Leads the user through signing in with Xcode to a team that has a key here. Xcode offers no way to do that for the user, so the
	/// window follows the accounts of Xcode, and Finish works only once the team is among them.
	/// </summary>
	public sealed partial class SignInXcodeWindow : Window
	{
		readonly IosSigningTeam team;

		SignInXcodeWindow(IosSigningTeam team)
		{
			this.team = team;
			InitializeComponent();
			purpose.Text = string.Format(Text("Xcode.Open.Purpose"), team.Name);
			accountStep.Text = string.Format(Text("Xcode.SignIn.Step2"), team.Name, team.Id);
			checkResult.Text = string.Format(Text("Xcode.Check.Waiting"), team.Name, team.Id);
			SigningTeamsWatcher.Follow(this, Show, team.Id);
		}

		/// <returns>True when Xcode is signed in to the team.</returns>
		public static bool Ask(IosSigningTeam team) => new SignInXcodeWindow(team) { Owner = AddSigningTeamWindow.OwnerOf() }.ShowDialog() == true;

		static string Text(string name) => StringParser.Parse("${res:Debugger.IosSigning." + name + "}");

		void Show(IReadOnlyList<IosSigningTeam> teams)
		{
			var known = teams.Where(other => other.IsInXcode).ToList();
			bool isFound = known.Any(other => other.Id == team.Id);
			checkPage.CanFinish = isFound;
			checkProgress.Visibility = isFound ? Visibility.Collapsed : Visibility.Visible;
			checkResult.Text = string.Format(Text(isFound ? "Xcode.Check.Found" : "Xcode.Check.Waiting"), team.Name, team.Id);
			checkHint.Text = isFound ? string.Empty
				: known.Count == 0 ? Text("Personal.None")
				: string.Format(Text("Xcode.Check.Others"), string.Join(", ", known.Select(other => new TeamChoice(other))), team.Name);
		}

		void OpenXcode(object sender, RoutedEventArgs e) => AddSigningTeamWindow.OpenXcode();

		void OnFinish(object sender, CancelRoutedEventArgs e) => DialogResult = true;
	}
}
