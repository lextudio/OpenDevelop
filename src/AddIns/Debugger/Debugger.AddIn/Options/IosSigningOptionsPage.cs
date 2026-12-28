#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Debugger.AddIn.Ios;
using Debugger.AddIn.Ios.Signing;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace Debugger.AddIn.Options
{
	/// <summary>Tools &gt; Options &gt; Tools &gt; iOS Signing: the teams that can sign, and the provisioning profiles of this Mac.</summary>
	[Contribution]
	public sealed class IosSigningOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:Debugger.IosSigning.Title}") {
			ParentCategory = KnownSettingCategories.Tools,
		};

		public override async Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			if (!OperatingSystem.IsMacOS())
				return new RemoteUserControl(new OptionsPageModel(), OtherSystemXaml);
			var model = new IosSigningOptionsModel();
			await model.LoadAsync(cancellationToken).ConfigureAwait(false);
			return new PageControl(model, Xaml);
		}

		/// <summary>Follows the accounts of Xcode while the page is there.</summary>
		sealed class PageControl : RemoteUserControl
		{
			readonly IosSigningOptionsModel model;

			public PageControl(IosSigningOptionsModel model, string xaml) : base(model, xaml) => this.model = model;

			public override Task ControlLoadedAsync(CancellationToken cancellationToken) => model.FollowXcodeAsync();

			protected override void Dispose(bool disposing)
			{
				if (disposing)
					model.StopFollowingXcode();
				base.Dispose(disposing);
			}
		}

		const string OtherSystemXaml = """
			<TextBlock xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:core="http://icsharpcode.net/sharpdevelop/core"
			           Margin="8" TextWrapping="Wrap" Foreground="{DynamicResource Foreground}" Text="{core:Localize Debugger.IosSigning.OnlyMac}" />
			""";

		const string Xaml = """
			<ScrollViewer xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			              xmlns:core="http://icsharpcode.net/sharpdevelop/core"
			              VerticalScrollBarVisibility="Auto" Foreground="{DynamicResource Foreground}">
			  <ScrollViewer.Resources>
			    <!-- A 16x16 icon; its text is the tool tip, and the name for a screen reader. -->
			    <Style x:Key="IconButton" TargetType="{x:Type Button}">
			      <Setter Property="Padding" Value="3" />
			      <Setter Property="Background" Value="Transparent" />
			      <Setter Property="BorderBrush" Value="Transparent" />
			      <Setter Property="VerticalAlignment" Value="Center" />
			      <Setter Property="AutomationProperties.Name" Value="{Binding ToolTip, RelativeSource={RelativeSource Self}}" />
			    </Style>
			    <Style x:Key="Icon" TargetType="{x:Type Image}">
			      <Setter Property="Width" Value="16" />
			      <Setter Property="Height" Value="16" />
			    </Style>
			    <Style x:Key="Heading" TargetType="{x:Type TextBlock}">
			      <Setter Property="FontWeight" Value="Bold" />
			      <Setter Property="VerticalAlignment" Value="Center" />
			    </Style>
			  </ScrollViewer.Resources>
			  <StackPanel Margin="8">
			    <DockPanel Margin="0,0,0,4">
			      <Button x:Name="IosSigningAddTeam" DockPanel.Dock="Right" Style="{StaticResource IconButton}" ToolTip="{core:Localize Debugger.IosSigning.AddTeam}" Command="{Binding AddCommand}">
			        <Image Source="{core:GetBitmap Icons.16x16.AddUser}" Style="{StaticResource Icon}" />
			      </Button>
			      <TextBlock Style="{StaticResource Heading}" Text="{core:Localize Debugger.IosSigning.Teams}" />
			    </DockPanel>
			    <ItemsControl x:Name="IosSigningTeams" ItemsSource="{Binding Teams}">
			      <ItemsControl.ItemTemplate>
			        <DataTemplate>
			          <DockPanel Margin="0,2">
			            <Button DockPanel.Dock="Right" Style="{StaticResource IconButton}" ToolTip="{core:Localize Debugger.IosSigning.RemoveTeam}" Command="{Binding RemoveCommand}" Visibility="{Binding KeyVisibility}">
			              <Image Source="{core:GetBitmap Icons.16x16.Delete}" Style="{StaticResource Icon}" />
			            </Button>
			            <Button DockPanel.Dock="Right" Style="{StaticResource IconButton}" ToolTip="{core:Localize Debugger.IosSigning.CheckTeam}" Command="{Binding CheckCommand}" Visibility="{Binding KeyVisibility}">
			              <Image Source="{core:GetBitmap Icons.16x16.Refresh}" Style="{StaticResource Icon}" />
			            </Button>
			            <Button DockPanel.Dock="Right" Style="{StaticResource IconButton}" ToolTip="{core:Localize Debugger.IosSigning.Xcode.Title}" Command="{Binding SignInCommand}" Visibility="{Binding SignInVisibility}">
			              <Image Source="{core:GetBitmap Icons.16x16.Link}" Style="{StaticResource Icon}" />
			            </Button>
			            <RadioButton GroupName="IosSigningTeam" VerticalAlignment="Center" IsChecked="{Binding IsDefault}" ToolTip="{core:Localize Debugger.IosSigning.DefaultTeam}">
			              <StackPanel>
			                <TextBlock Text="{Binding Name}" />
			                <TextBlock Opacity="0.7" TextWrapping="Wrap" Text="{Binding State}" />
			              </StackPanel>
			            </RadioButton>
			          </DockPanel>
			        </DataTemplate>
			      </ItemsControl.ItemTemplate>
			    </ItemsControl>
			    <TextBlock Opacity="0.7" TextWrapping="Wrap" Margin="0,4,0,16" Text="{Binding TeamsHint}" />

			    <TextBlock Style="{StaticResource Heading}" Margin="0,0,0,6" Text="{core:Localize Debugger.IosSigning.NewProjects}" />
			    <Label Padding="0,0,0,3" Target="{Binding ElementName=IosSigningPrefix}" Content="{core:Localize Debugger.IosSigning.Prefix}" />
			    <TextBox x:Name="IosSigningPrefix" MinHeight="24" VerticalContentAlignment="Center" Text="{Binding DefaultTeam.Prefix, UpdateSourceTrigger=PropertyChanged}" IsEnabled="{Binding HasTeam}" />
			    <TextBlock Opacity="0.7" TextWrapping="Wrap" Margin="0,3,0,8" Text="{core:Localize Debugger.IosSigning.PrefixHint}" />
			    <Label Padding="0,0,0,3" Target="{Binding ElementName=IosSigningCreation}" Content="{core:Localize Debugger.IosSigning.Creation}" />
			    <ComboBox x:Name="IosSigningCreation" ItemsSource="{Binding CreationNames}" SelectedIndex="{Binding CreationIndex}" Margin="0,0,0,16" />

			    <DockPanel Margin="0,0,0,4">
			      <Button DockPanel.Dock="Right" Style="{StaticResource IconButton}" ToolTip="{core:Localize Debugger.IosSigning.RefreshProfiles}" Command="{Binding RefreshCommand}">
			        <Image Source="{core:GetBitmap Icons.16x16.Refresh}" Style="{StaticResource Icon}" />
			      </Button>
			      <TextBlock Style="{StaticResource Heading}" Text="{core:Localize Debugger.IosSigning.Profiles}" />
			    </DockPanel>
			    <ItemsControl x:Name="IosSigningProfiles" ItemsSource="{Binding Profiles}">
			      <ItemsControl.ItemTemplate>
			        <DataTemplate>
			          <StackPanel Margin="0,2,0,6">
			            <TextBlock TextWrapping="Wrap" Text="{Binding ApplicationId}" />
			            <TextBlock Opacity="0.7" TextWrapping="Wrap" Text="{Binding State}" />
			          </StackPanel>
			        </DataTemplate>
			      </ItemsControl.ItemTemplate>
			    </ItemsControl>
			    <TextBlock Opacity="0.7" TextWrapping="Wrap" Text="{core:Localize Debugger.IosSigning.ProfilesHint}" />
			  </StackPanel>
			</ScrollViewer>
			""";
	}

	/// <summary>A team in the page's list.</summary>
	public sealed class IosSigningTeamRow : NotifyPropertyChangedObject
	{
		bool isDefault;
		string state;
		string prefix;

		internal IosSigningTeamRow(IosSigningTeam team, bool isDefault, string prefix, Func<IosSigningTeamRow, Task> remove, Func<IosSigningTeamRow, Task> signIn)
		{
			Team = team;
			this.prefix = prefix;
			this.isDefault = isDefault;
			state = team.HasKey ? Text("SourceKey") + " · " + XcodeState : Text("SourceXcode");
			Name = new TeamChoice(team).ToString();
			CheckCommand = new AsyncCommand((_, cancellationToken) => CheckAsync(cancellationToken));
			RemoveCommand = new AsyncCommand((_, _) => remove(this));
			SignInCommand = new AsyncCommand((_, _) => signIn(this));
		}

		internal static string Text(string name) => StringParser.Parse("${res:Debugger.IosSigning." + name + "}");

		internal IosSigningTeam Team { get; }
		public string Name { get; }
		public AsyncCommand CheckCommand { get; }
		public AsyncCommand RemoveCommand { get; }
		public AsyncCommand SignInCommand { get; }
		string XcodeState => Text(Team.IsInXcode ? "SourceXcode" : "NotInXcode");
		/// <summary>A team of Xcode is removed there.</summary>
		public string KeyVisibility => Team.HasKey ? "Visible" : "Collapsed";

		/// <summary>A team with a key works here without Xcode; signed in there too, both programs show it.</summary>
		public string SignInVisibility => Team.HasKey && !Team.IsInXcode ? "Visible" : "Collapsed";

		public bool IsDefault {
			get => isDefault;
			set => SetProperty(ref isDefault, value);
		}

		/// <summary>What suggested application ids of this team start with.</summary>
		public string Prefix {
			get => prefix;
			set => SetProperty(ref prefix, value ?? string.Empty);
		}

		public string State {
			get => state;
			set => SetProperty(ref state, value);
		}

		async Task CheckAsync(CancellationToken cancellationToken)
		{
			State = Text("Check.Running");
			try {
				string pem = IosSigningSettings.ReadKey(Team) ?? throw new IosSigningException("${res:Debugger.IosSigning.Error.KeyMissing}");
				await new AppStoreConnectKey(Team.KeyId!, Team.IssuerId!, pem).FindTeamAsync(cancellationToken).ConfigureAwait(false);
				State = Text("SourceKey") + " · " + Text("Connected") + " · " + XcodeState;
			} catch (IosSigningException ex) {
				State = ex.Message;
			}
		}
	}

	/// <summary>A provisioning profile in the page's list.</summary>
	public sealed record IosSigningProfileRow(string ApplicationId, string State);

	/// <summary>The page's state. Teams are added and removed at once; the rest is stored when the user accepts the Options dialog.</summary>
	public sealed class IosSigningOptionsModel : OptionsPageModel
	{
		int creationIndex = (int)IosSigningSettings.ProfileCreation;
		string teamsHint = string.Empty;
		IosSigningTeamRow? defaultTeam;
		SigningTeamsWatcher? watcher;
		bool isClosed;

		internal IosSigningOptionsModel()
		{
			AddCommand = new AsyncCommand(async (_, cancellationToken) => {
				if (await SD.MainThread.InvokeAsync(() => AddSigningTeamWindow.Ask(null)).ConfigureAwait(false) != null)
					await LoadTeamsAsync(cancellationToken).ConfigureAwait(false);
			});
			RefreshCommand = new AsyncCommand((_, _) => LoadProfilesAsync());
			Saved += (_, _) => Save();
			Teams.CollectionChanged += (_, e) => {
				foreach (var row in e.NewItems?.OfType<IosSigningTeamRow>() ?? Enumerable.Empty<IosSigningTeamRow>()) {
					row.PropertyChanged += (_, change) => {
						if (change.PropertyName == nameof(IosSigningTeamRow.IsDefault))
							UpdateDefaultTeam();
					};
				}
				UpdateDefaultTeam();
			};
		}

		public ObservableCollection<IosSigningTeamRow> Teams { get; } = new();
		public ObservableCollection<IosSigningProfileRow> Profiles { get; } = new();
		public AsyncCommand AddCommand { get; }
		public AsyncCommand RefreshCommand { get; }

		public string TeamsHint {
			get => teamsHint;
			set => SetProperty(ref teamsHint, value);
		}

		/// <summary>The team whose prefix is shown.</summary>
		public IosSigningTeamRow? DefaultTeam {
			get => defaultTeam;
			private set {
				if (SetProperty(ref defaultTeam, value))
					RaiseNotifyPropertyChangedEvent(nameof(HasTeam));
			}
		}

		public bool HasTeam => defaultTeam != null;

		void UpdateDefaultTeam() => DefaultTeam = Teams.FirstOrDefault(row => row.IsDefault);

		public string[] CreationNames { get; } = { IosSigningTeamRow.Text("Creation.Ask"), IosSigningTeamRow.Text("Creation.Automatic"), IosSigningTeamRow.Text("Creation.Never") };

		public int CreationIndex {
			get => creationIndex;
			set => SetProperty(ref creationIndex, value);
		}

		internal async Task LoadAsync(CancellationToken cancellationToken)
		{
			await LoadTeamsAsync(cancellationToken).ConfigureAwait(false);
			await LoadProfilesAsync().ConfigureAwait(false);
		}

		internal async Task FollowXcodeAsync() => await SD.MainThread.InvokeAsync(() => {
			if (!isClosed)
				watcher ??= new SigningTeamsWatcher(Show);
		}).ConfigureAwait(false);

		internal void StopFollowingXcode() => SD.MainThread.InvokeIfRequired(() => {
			isClosed = true;
			watcher?.Dispose();
		});

		async Task LoadTeamsAsync(CancellationToken cancellationToken)
		{
			var teams = await IosSigningSettings.ReadTeamsAsync(cancellationToken).ConfigureAwait(false);
			await SD.MainThread.InvokeAsync(() => Show(teams)).ConfigureAwait(false);
		}

		void Show(IReadOnlyList<IosSigningTeam> teams)
		{
			var old = Teams.ToList();
			if (TeamsHint.Length > 0 && old.Select(row => row.Team).SequenceEqual(teams))
				return;
			string chosen = old.FirstOrDefault(row => row.IsDefault)?.Team.Id ?? IosSigningSettings.DefaultTeamId;
			if (teams.All(team => team.Id != chosen))
				chosen = teams.FirstOrDefault()?.Id ?? string.Empty;
			Teams.Clear();
			foreach (var team in teams) {
				var shown = old.FirstOrDefault(row => row.Team.Id == team.Id);
				var row = new IosSigningTeamRow(team, team.Id == chosen, shown?.Prefix ?? IosSigningSettings.GetIdPrefix(team.Id), RemoveAsync, SignInAsync);
				if (shown?.Team == team)
					row.State = shown.State;
				Teams.Add(row);
			}
			TeamsHint = IosSigningTeamRow.Text(teams.Count == 0 ? "NoTeams" : "TeamsHint");
		}

		async Task SignInAsync(IosSigningTeamRow row)
		{
			await SD.MainThread.InvokeAsync(() => SignInXcodeWindow.Ask(row.Team)).ConfigureAwait(false);
			await LoadTeamsAsync(CancellationToken.None).ConfigureAwait(false);
		}

		async Task RemoveAsync(IosSigningTeamRow row)
		{
			bool isSure = await SD.MainThread.InvokeAsync(() => SD.MessageService.AskQuestion(string.Format(IosSigningTeamRow.Text("RemoveQuestion"), row.Name), IosSigningTeamRow.Text("RemoveTeam"))).ConfigureAwait(false);
			if (!isSure)
				return;
			IosSigningSettings.Remove(row.Team);
			await LoadTeamsAsync(CancellationToken.None).ConfigureAwait(false);
		}

		async Task LoadProfilesAsync()
		{
			var profiles = await Task.Run(ProvisioningProfile.ReadInstalled).ConfigureAwait(false);
			await SD.MainThread.InvokeAsync(() => {
				Profiles.Clear();
				foreach (var profile in profiles.Where(profile => profile.IsForDevelopment).OrderBy(profile => profile.ApplicationId, StringComparer.Ordinal).ThenByDescending(profile => profile.Expires)) {
					string date = profile.Expires.LocalDateTime.ToString("d", CultureInfo.CurrentCulture);
					Profiles.Add(new IosSigningProfileRow(profile.ApplicationId,
						profile.TeamName + " · " + string.Format(IosSigningTeamRow.Text(profile.Expires > DateTimeOffset.Now ? "Expires" : "Expired"), date)));
				}
			}).ConfigureAwait(false);
		}

		void Save()
		{
			if (Teams.FirstOrDefault(row => row.IsDefault) is { } row)
				IosSigningSettings.DefaultTeamId = row.Team.Id;
			foreach (var team in Teams)
				IosSigningSettings.SetIdPrefix(team.Team.Id, team.Prefix.Trim().TrimEnd('.'));
			IosSigningSettings.ProfileCreation = (IosProfileCreation)Math.Clamp(CreationIndex, 0, 2);
		}
	}
}
