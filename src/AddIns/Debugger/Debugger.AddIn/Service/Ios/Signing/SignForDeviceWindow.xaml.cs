#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;

namespace Debugger.AddIn.Ios.Signing
{
	/// <summary>What the user decided for a project and its device.</summary>
	/// <param name="Profile">Null: to run in a simulator instead.</param>
	public sealed record SigningDecision(IosSigningTeam? Team, string ApplicationId, ProvisioningProfile? Profile, bool RenewsByItself);

	/// <summary>Shown when a project is to run on a device for which it has no provisioning profile, and creates one.</summary>
	public sealed partial class SignForDeviceWindow : Window
	{
		readonly IosDevice device;
		readonly string projectName;
		readonly string declaredId;
		CancellationTokenSource? creating;
		string suggestedId = string.Empty;
		SigningDecision? decision;

		SignForDeviceWindow(string projectName, string declaredId, IosDevice device)
		{
			this.projectName = projectName;
			this.declaredId = declaredId;
			this.device = device;
			InitializeComponent();
			introduction.Text = string.Format(Text("Sign.Introduction"), projectName, device.Name);
			deviceText.Text = device.Name + " (iOS " + device.OSVersion + ")";
			Closed += (_, _) => creating?.Cancel();
		}

		/// <param name="applicationId">The id that the user chose earlier; null or empty for a suggestion.</param>
		/// <returns>Null when the user cancelled.</returns>
		public static SigningDecision? Ask(string projectName, string declaredId, IosDevice device, IReadOnlyList<IosSigningTeam> teams, string? teamId, string? applicationId, bool renews)
		{
			var window = new SignForDeviceWindow(projectName, declaredId, device) { Owner = AddSigningTeamWindow.OwnerOf() };
			window.renewBox.IsChecked = renews;
			window.Show(teams, teamId);
			if (!string.IsNullOrEmpty(applicationId))
				window.idBox.Text = applicationId;
			return window.ShowDialog() == true ? window.decision : null;
		}

		static string Text(string name) => StringParser.Parse("${res:Debugger.IosSigning." + name + "}");

		IosSigningTeam? Team => (teamBox.SelectedItem as TeamChoice)?.Team;

		void Show(IReadOnlyList<IosSigningTeam> teams, string? teamId)
		{
			var choices = teams.Select(team => new TeamChoice(team)).ToList();
			teamBox.ItemsSource = choices;
			teamBox.SelectedItem = choices.FirstOrDefault(choice => choice.Team.Id == teamId) ?? choices.FirstOrDefault(choice => choice.Team.Id == IosSigningSettings.DefaultTeamId) ?? choices.FirstOrDefault();
			TeamChanged(this, null);
		}

		void TeamChanged(object sender, SelectionChangedEventArgs? e)
		{
			string suggestion = IosProvisioning.SuggestId(declaredId, projectName, IosSigningSettings.GetIdPrefix(Team?.Id), Team?.IsFree == true);
			// What the user typed stays
			if (idBox.Text == suggestedId)
				idBox.Text = suggestion;
			suggestedId = suggestion;
			consequence.Text = Team == null ? Text("Sign.NoTeam") : string.Format(Text(Team.IsFree ? "Sign.ConsequenceFree" : "Sign.Consequence"), Team.Name);
			Update();
		}

		void IdChanged(object sender, TextChangedEventArgs e) => Update();

		void Update()
		{
			bool isId = IosProvisioning.IsApplicationId(idBox.Text.Trim());
			createButton.IsEnabled = Team != null && isId && creating == null;
			ShowProblem(isId || idBox.Text.Length == 0 ? null : Text("Sign.BadId"));
		}

		void ShowProblem(string? text)
		{
			problem.Text = text ?? string.Empty;
			problem.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
		}

		void AddTeam(object sender, RoutedEventArgs e) => AddTeamAsync().FireAndForget();

		async Task AddTeamAsync()
		{
			if (AddSigningTeamWindow.Ask(this) is { } added)
				Show(await IosSigningSettings.ReadTeamsAsync(CancellationToken.None), added.Id);
		}

		void Create(object sender, RoutedEventArgs e) => CreateAsync(Team!, idBox.Text.Trim()).FireAndForget();

		async Task CreateAsync(IosSigningTeam team, string applicationId)
		{
			var cancellation = creating = new CancellationTokenSource();
			fields.IsEnabled = renewBox.IsEnabled = simulatorButton.IsEnabled = false;
			progress.Visibility = Visibility.Visible;
			Update();
			string? failure = null;
			try {
				var profile = await Task.Run(() => IosProvisioning.CreateAsync(team, applicationId, device.Udid, cancellation.Token));
				if (cancellation.IsCancellationRequested)
					return;
				decision = new SigningDecision(team, applicationId, profile, renewBox.IsChecked == true);
				DialogResult = true;
				return;
			} catch (OperationCanceledException) {
				return;
			} catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
				failure = ex.Message;
			}
			creating = null;
			fields.IsEnabled = renewBox.IsEnabled = simulatorButton.IsEnabled = true;
			progress.Visibility = Visibility.Collapsed;
			Update();
			ShowProblem(failure);
		}

		void UseSimulator(object sender, RoutedEventArgs e)
		{
			decision = new SigningDecision(null, declaredId, null, false);
			DialogResult = true;
		}
	}
}
