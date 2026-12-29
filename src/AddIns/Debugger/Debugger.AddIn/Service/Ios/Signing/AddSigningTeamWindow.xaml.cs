#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using Microsoft.Win32;
using Xceed.Wpf.Toolkit;
using Xceed.Wpf.Toolkit.Core;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>Leads the user through adding a paid team with a key of App Store Connect: Apple checks Mac applications for whoever has one.</summary>
	public sealed partial class AddSigningTeamWindow : Window
	{
		CancellationTokenSource? checking;
		AppStoreConnectKey? key;
		IosSigningTeam? team;

		AddSigningTeamWindow()
		{
			InitializeComponent();
			Closed += (_, _) => checking?.Cancel();
		}

		/// <returns>The team that was added; null when the user cancelled.</returns>
		public static IosSigningTeam? Ask(Window owner)
		{
			var window = new AddSigningTeamWindow { Owner = owner };
			return window.ShowDialog() == true ? window.team : null;
		}

		/// <summary>A dialog that is open already, or the main window.</summary>
		internal static Window OwnerOf() => Application.Current.Windows.OfType<Window>().LastOrDefault(window => window.IsActive) ?? SD.Workbench.MainWindow;

		static string Text(string name) => StringParser.Parse("${res:Debugger.IosSigning." + name + "}");

		internal static void Open(string address)
		{
			try {
				Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException) {
				SD.MessageService.ShowError(ex.Message);
			}
		}

		void OpenKeysPage(object sender, RoutedEventArgs e) => Open("https://appstoreconnect.apple.com/access/integrations/api");

		void OpenMembershipPage(object sender, RoutedEventArgs e) => Open("https://developer.apple.com/account#MembershipDetailsCard");

		void OnPageChanged(object sender, RoutedEventArgs e)
		{
			checking?.Cancel();
			if (wizard.CurrentPage == checkPage)
				CheckAsync().FireAndForget();
		}

		// The key's file

		void BrowseFile(object sender, RoutedEventArgs e)
		{
			var dialog = new OpenFileDialog {
				Filter = Text("Key.Filter") + " (*.p8)|*.p8",
				InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
			};
			if (dialog.ShowDialog(this) == true)
				fileBox.Text = dialog.FileName;
		}

		static string? DraggedFile(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files ? files[0] : null;

		void FileDragOver(object sender, DragEventArgs e)
		{
			e.Effects = DraggedFile(e) == null ? DragDropEffects.None : DragDropEffects.Copy;
			e.Handled = true;
		}

		void FileDropped(object sender, DragEventArgs e)
		{
			if (DraggedFile(e) is { } file)
				fileBox.Text = file;
			e.Handled = true;
		}

		void FileChanged(object sender, TextChangedEventArgs e)
		{
			if (AppStoreConnectKey.KeyIdOf(fileBox.Text.Trim()) is { } id)
				keyIdBox.Text = id;
			KeyChanged(sender, e);
		}

		void KeyChanged(object sender, TextChangedEventArgs e)
		{
			key = null;
			string problem = string.Empty;
			string file = fileBox.Text.Trim();
			if (file.Length > 0) {
				string? pem = ReadKeyFile(file);
				if (pem == null)
					problem = Text("Key.NoKeyFile");
				else if (keyIdBox.Text.Length > 0 && !AppStoreConnectKey.IsKeyId(keyIdBox.Text))
					problem = Text("Key.BadId");
				else if (issuerBox.Text.Trim().Length > 0 && !Guid.TryParse(issuerBox.Text.Trim(), out _))
					problem = Text("Key.BadIssuer");
				else if (keyIdBox.Text.Length > 0 && issuerBox.Text.Trim().Length > 0)
					key = new AppStoreConnectKey(keyIdBox.Text, issuerBox.Text.Trim(), pem);
			}
			keyProblem.Text = problem;
			keyPage.CanSelectNextPage = key != null;
		}

		static string? ReadKeyFile(string file)
		{
			try {
				var info = new FileInfo(file);
				if (!info.Exists || info.Length > 10_000)
					return null;
				string text = File.ReadAllText(file);
				return AppStoreConnectKey.IsKeyFile(text) ? text : null;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
				return null;
			}
		}

		// Asking Apple

		async Task CheckAsync()
		{
			var cancellation = checking = new CancellationTokenSource();
			team = null;
			checkPage.CanFinish = false;
			checkProgress.Visibility = Visibility.Visible;
			teamIdPanel.Visibility = Visibility.Collapsed;
			checkResult.Text = Text("Check.Running");
			try {
				var found = await key!.FindTeamAsync(cancellation.Token);
				if (cancellation.IsCancellationRequested)
					return;
				if (found == null) {
					checkResult.Text = Text("Check.NoTeam");
					teamIdPanel.Visibility = Visibility.Visible;
					TeamIdChanged(this, null);
				} else {
					team = found;
					checkResult.Text = string.Format(Text("Check.Found"), found.Name, found.Id);
					checkPage.CanFinish = true;
				}
			} catch (OperationCanceledException) {
				return;
			} catch (IosSigningException ex) {
				if (cancellation.IsCancellationRequested)
					return;
				checkResult.Text = ex.Message;
			}
			checkProgress.Visibility = Visibility.Collapsed;
		}

		void TeamIdChanged(object sender, TextChangedEventArgs? e)
		{
			bool isId = AppStoreConnectKey.IsTeamId(teamIdBox.Text);
			team = isId && key != null ? new IosSigningTeam(teamIdBox.Text, teamIdBox.Text, false, key.KeyId, key.IssuerId) : null;
			checkPage.CanFinish = isId;
		}

		void OnFinish(object sender, CancelRoutedEventArgs e)
		{
			if (team == null)
				return;
			if (!IosSigningSettings.Add(team, key!.Pem)) {
				SD.MessageService.ShowError(Text("Error.Keychain"));
				return;
			}
			DialogResult = true;
		}
	}

	/// <summary>A team as a list shows it.</summary>
	sealed record TeamChoice(IosSigningTeam Team)
	{
		public override string ToString() => string.Format(StringParser.Parse(Team.IsFree ? "${res:Debugger.IosSigning.TeamFree}" : "${res:Debugger.IosSigning.TeamPaid}"), Team.Name)
			// Each Apple Account has a free team, and those of two accounts of one person have the same name
			+ (Team.IsFree ? " · " + Team.Id : string.Empty);
	}
}
