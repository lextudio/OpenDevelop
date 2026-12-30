#nullable enable
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using Microsoft.Win32;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using Xceed.Wpf.Toolkit;
using Xceed.Wpf.Toolkit.Core;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>Tools &gt; Sign Mac Application: only on a Mac, where codesign and Apple's tools are.</summary>
	[Contribution]
	public sealed class SignMacApplicationCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Debugger.MacSigning.Command}") {
			Placements = OperatingSystem.IsMacOS() ? [CommandPlacement.KnownPlacements.ToolsMenu] : [],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
			SD.MainThread.InvokeAsync(() => { new MacNotarizationWindow { Owner = AddSigningTeamWindow.OwnerOf() }.ShowDialog(); });
	}

	/// <summary>Leads the user from an application to what others can run, through the certificate when it is wanted and missing. The publish wizard shows only the page with the certificate.</summary>
	public sealed partial class MacNotarizationWindow : Window
	{
		readonly CancellationTokenSource closing = new();
		IosSigningTeam? team;
		string? identity;
		string? request;
		string? result;
		readonly bool isCertificateOnly;
		bool isImporting, isSearching;

		internal MacNotarizationWindow()
		{
			InitializeComponent();
			wizard.CurrentPage = applicationPage;
			applicationPage.NextPage = resultPage;
			resultPage.PreviousPage = applicationPage;
			// Back from the last page never leads to the certificate, which is there by then
			certificatePage.PreviousPage = runPage.PreviousPage = resultPage;
			ReadTeams(null);
			signedButton.IsChecked = imageButton.IsChecked = true;
			Closed += (_, _) => closing.Cancel();
		}

		MacNotarizationWindow(IosSigningTeam certificateOf)
		{
			isCertificateOnly = true;
			team = certificateOf;
			InitializeComponent();
			// The next page is never shown; without one the button would be off
			certificatePage.NextPage = runPage;
			certificatePage.BackButtonVisibility = WizardPageButtonVisibility.Hidden;
			wizard.CurrentPage = certificatePage;
			Closed += (_, _) => closing.Cancel();
		}

		/// <summary>True when the keychain has the team's certificate afterwards.</summary>
		public static bool AskForCertificate(Window owner, IosSigningTeam team) => new MacNotarizationWindow(team) { Owner = owner }.ShowDialog() == true;

		static string Text(string name) => StringParser.Parse("${res:Debugger.MacSigning." + name + "}");

		static string Downloads => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

		// The result

		void ChoiceChanged(object sender, RoutedEventArgs e) => UpdateResultPage();

		void FolderChanged(object sender, TextChangedEventArgs e) => UpdateResultPage();

		bool IsSigned => signedButton.IsChecked == true;

		void UpdateResultPage()
		{
			resultPage.NextPage = !IsSigned || identity != null ? runPage : certificatePage;
			resultPage.CanSelectNextPage = Path.IsPathRooted(folderBox.Text.Trim()) && (!IsSigned || team != null && !isSearching);
		}

		void BrowseFolder(object sender, RoutedEventArgs e)
		{
			if (SD.FileService.BrowseForFolder(Text("Result.Folder"), folderBox.Text.Trim()) is { Length: > 0 } folder)
				folderBox.Text = folder;
		}

		// The application and the team

		void ReadTeams(string? selected)
		{
			// Only a key can ask Apple for the check; an account in Xcode cannot
			var teams = IosSigningSettings.AddedTeams.Where(added => added.HasKey).Select(added => new TeamChoice(added)).ToList();
			teamBox.ItemsSource = teams;
			removeTeamButton.IsEnabled = teams.Count > 0;
			teamBox.SelectedItem = teams.FirstOrDefault(choice => choice.Team.Id == (selected ?? IosSigningSettings.DefaultTeamId)) ?? teams.FirstOrDefault();
		}

		void AddTeam(object sender, RoutedEventArgs e)
		{
			if (AddSigningTeamWindow.Ask(this) is { } added)
				ReadTeams(added.Id);
		}

		void RemoveTeam(object sender, RoutedEventArgs e)
		{
			if (team == null || !SD.MessageService.AskQuestion(StringParser.Format("${res:Debugger.IosSigning.RemoveQuestion}", team.Name), "${res:Debugger.IosSigning.RemoveTeam}"))
				return;
			IosSigningSettings.Remove(team);
			ReadTeams(null);
		}

		void TeamChanged(object sender, SelectionChangedEventArgs e) => FindCertificateAsync().FireAndForget();

		async Task FindCertificateAsync()
		{
			var chosen = team = (teamBox.SelectedItem as TeamChoice)?.Team;
			identity = request = null;
			requestResult.Text = certificateBox.Text = string.Empty;
			isSearching = chosen != null;
			UpdateResultPage();
			if (chosen == null)
				return;
			string? found = null;
			try {
				found = await DeveloperIdCertificate.FindAsync(chosen.Id, true, closing.Token);
			} catch (OperationCanceledException) {
				return;
			}
			if (chosen != team)
				return;
			identity = found;
			isSearching = false;
			UpdateResultPage();
		}

		string ApplicationPath => Path.TrimEndingDirectorySeparator(applicationBox.Text.Trim());

		void ApplicationChanged(object sender, TextChangedEventArgs e) => UpdateApplicationPage();

		void UpdateApplicationPage()
		{
			bool isApplication = MacNotarization.IsApplication(ApplicationPath);
			string? unsignable = isApplication ? MacNotarization.FindUnsignableFolder(ApplicationPath) : null;
			applicationProblem.Text = unsignable != null ? string.Format(Text("Error.FolderWithDot"), unsignable)
				: isApplication || ApplicationPath.Length == 0 ? string.Empty : Text("Error.NoApplication");
			applicationPage.CanSelectNextPage = isApplication && unsignable == null;
			if (isApplication)
				folderBox.Text = Path.GetDirectoryName(Path.GetFullPath(ApplicationPath));
		}

		void BrowseApplication(object sender, RoutedEventArgs e) => BrowseApplicationAsync().FireAndForget();

		/// <summary>With macOS's own window: an application is a folder there, and the usual dialog for files opens it instead of choosing it.</summary>
		async Task BrowseApplicationAsync()
		{
			try {
				var (exitCode, output) = await IosProvisioning.RunToolAsync("/usr/bin/osascript", MacNotarization.ChooseApplicationScript, closing.Token);
				// Cancel is an error of the script
				if (exitCode == 0 && output.Trim() is { Length: > 0 } chosen)
					applicationBox.Text = Path.TrimEndingDirectorySeparator(chosen);
			} catch (OperationCanceledException) {
			}
		}

		void BrowseCertificate(object sender, RoutedEventArgs e) => Browse(certificateBox, Text("Certificate.File") + " (*.cer)|*.cer", Downloads);

		void Browse(TextBox box, string filter, string? folder)
		{
			// An application is a folder, which is no existing file
			var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = false, CheckPathExists = false };
			if (folder != null)
				dialog.InitialDirectory = folder;
			if (dialog.ShowDialog(this) == true)
				box.Text = dialog.FileName;
		}

		static string? DraggedFile(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files ? files[0] : null;

		void FileDragOver(object sender, DragEventArgs e)
		{
			e.Effects = DraggedFile(e) == null ? DragDropEffects.None : DragDropEffects.Copy;
			e.Handled = true;
		}

		void ApplicationDropped(object sender, DragEventArgs e) => Drop(applicationBox, e);

		void CertificateDropped(object sender, DragEventArgs e) => Drop(certificateBox, e);

		static void Drop(TextBox box, DragEventArgs e)
		{
			if (DraggedFile(e) is { } file)
				box.Text = file;
			e.Handled = true;
		}

		// The certificate

		void RequestCertificate(object sender, RoutedEventArgs e) => RequestCertificateAsync().FireAndForget();

		async Task RequestCertificateAsync()
		{
			try {
				// One key for all clicks: Apple's certificate fits only the key of the request that was sent
				request ??= await DeveloperIdCertificate.CreateRequestAsync(team!, closing.Token);
				string file = Path.Combine(Directory.Exists(Downloads) ? Downloads : Path.GetTempPath(), "DeveloperID-" + team!.Id + ".certSigningRequest");
				await File.WriteAllTextAsync(file, request, closing.Token);
				requestResult.Text = string.Format(Text("Certificate.Saved"), file);
				AddSigningTeamWindow.Open("https://developer.apple.com/account/resources/certificates/add");
			} catch (OperationCanceledException) {
			} catch (Exception ex) when (ex is IosSigningException or IOException or UnauthorizedAccessException) {
				requestResult.Text = ex.Message;
			}
		}

		void CertificateChanged(object sender, TextChangedEventArgs e)
		{
			string file = certificateBox.Text.Trim();
			string? problem = null;
			if (file.Length > 0) {
				try {
					problem = new FileInfo(file) is { Exists: true, Length: < 100_000 } ? DeveloperIdCertificate.Check(File.ReadAllBytes(file), team!.Id, DateTime.Now) : "NoCertificate";
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
					problem = "NoCertificate";
				}
			}
			certificateProblem.Text = problem == null ? string.Empty : string.Format(Text("Error." + problem), team!.Name);
			certificatePage.CanSelectNextPage = file.Length > 0 && problem == null;
		}

		void OnNext(object sender, CancelRoutedEventArgs e)
		{
			if (wizard.CurrentPage != certificatePage || identity != null)
				return;
			// The next page comes when the keychain has the certificate
			e.Cancel = true;
			if (!isImporting)
				ImportCertificateAsync().FireAndForget();
		}

		async Task ImportCertificateAsync()
		{
			isImporting = true;
			try {
				await DeveloperIdCertificate.ImportAsync(certificateBox.Text.Trim(), team!.Id, closing.Token);
				identity = await DeveloperIdCertificate.FindAsync(team.Id, true, closing.Token);
				if (isCertificateOnly) {
					if (identity != null)
						DialogResult = true;
					return;
				}
				UpdateResultPage();
				wizard.CurrentPage = runPage;
			} catch (OperationCanceledException) {
			} catch (IosSigningException ex) {
				certificateProblem.Text = ex.Message;
			} finally {
				isImporting = false;
			}
		}

		// Signing

		void OnPageChanged(object sender, RoutedEventArgs e)
		{
			if (wizard.CurrentPage == runPage)
				RunAsync().FireAndForget();
		}

		async Task RunAsync()
		{
			result = null;
			runResult.Visibility = showButton.Visibility = Visibility.Collapsed;
			runPage.CanFinish = runPage.CanSelectPreviousPage = false;
			var package = new MacPackage(ApplicationPath, IsSigned ? identity! : "-", IsSigned ? team : null, folderBox.Text.Trim(), imageButton.IsChecked == true, zipBox.IsChecked == true);
			runSteps.Reset(MacNotarization.GetSteps(package).Select(Text));
			IProgress<string> report = new Progress<string>(name => runSteps.Begin(Text(name)));
			IProgress<(string Detail, int Done, int Total)> progress = new Progress<(string Detail, int Done, int Total)>(now => runSteps.Report(now.Detail, now.Done, now.Total));
			try {
				var results = await Task.Run(() => MacNotarization.CreateAsync(package, report.Report, closing.Token, (detail, done, total) => progress.Report((StringParser.Parse(detail), done, total))));
				result = results[0];
				runResult.Text = string.Format(Text(IsSigned ? "Run.Done" : "Run.DoneUnsigned"), string.Join("\n", results));
				showButton.Visibility = Visibility.Visible;
				runPage.CanFinish = true;
			} catch (OperationCanceledException) {
				return;
			} catch (IosSigningException ex) {
				runResult.Text = ex.Message;
				runPage.CanSelectPreviousPage = true;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				runResult.Text = ex.Message;
				runPage.CanSelectPreviousPage = true;
			}
			runResult.Visibility = Visibility.Visible;
			runSteps.End(result != null);
		}

		void ShowImage(object sender, RoutedEventArgs e)
		{
			try {
				ShellOpener.Current.ShowInFolder(result!);
			} catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) {
				SD.MessageService.ShowError(ex.Message);
			}
		}
	}
}
