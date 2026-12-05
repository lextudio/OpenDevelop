using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.RegExpTk.Portable;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.RegExpTk
{
	[Contribution]
	public sealed class RegExpTkExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.RegExpTk", new Version(1, 0), "Markus Palme", "Regular Expressions Toolkit", "Testing toolkit for regular expressions"),
		};
	}

	/// <summary>Tools &gt; Regular Expressions Toolkit: shows the toolkit's tool window.</summary>
	[Contribution]
	public sealed class RegExpTkCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.ToolsMenu.RegularExpressionToolkit}") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> Extensibility.Shell().ShowToolWindowAsync<RegExpTkToolWindow>(activate: true, cancellationToken);
	}

	/// <summary>
	/// The toolkit: a pattern, its options and a test input; Find lists the matches and, with Replace on, the replaced
	/// text. The XAML is rendered by the IDE, which localizes it ({core:Localize}); the logic runs here.
	/// </summary>
	[Contribution]
	public sealed class RegExpTkToolWindow : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration => new("${res:RegExpTk.Title}") {
			Placement = ToolWindowPlacement.Floating,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			var data = new RegExpTkData();
			data.ShowGroupsRequested = match => ShowGroupsAsync(match, CancellationToken.None);
			return Task.FromResult(new RemoteUserControl(data, Xaml));
		}

		Task ShowGroupsAsync(MatchRow match, CancellationToken cancellationToken)
		{
			using var content = new RemoteUserControl(new GroupsData(match), GroupsXaml);
			return Extensibility.Shell().ShowDialogAsync(content, "${res:RegExpTk.GroupForm.Title}", DialogOption.Close, cancellationToken);
		}

		internal const string Xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			      xmlns:core="http://icsharpcode.net/sharpdevelop/core" Margin="6" MinWidth="500" MinHeight="400">
			  <Grid.RowDefinitions>
			    <RowDefinition Height="Auto" />
			    <RowDefinition Height="Auto" />
			    <RowDefinition Height="Auto" />
			    <RowDefinition Height="*" />
			    <RowDefinition Height="Auto" />
			    <RowDefinition Height="Auto" />
			    <RowDefinition Height="*" />
			    <RowDefinition Height="Auto" />
			  </Grid.RowDefinitions>
			  <Grid Grid.Row="0" Margin="0,0,0,4">
			    <Grid.ColumnDefinitions>
			      <ColumnDefinition Width="Auto" />
			      <ColumnDefinition Width="*" />
			      <ColumnDefinition Width="Auto" />
			    </Grid.ColumnDefinitions>
			    <Label Grid.Column="0" Content="{core:Localize RegExpTk.Regex}" Margin="0,0,4,0" VerticalContentAlignment="Center" />
			    <TextBox Grid.Column="1" x:Name="PatternBox" Text="{Binding Pattern, UpdateSourceTrigger=PropertyChanged}">
			      <TextBox.InputBindings>
			        <KeyBinding Key="Enter" Command="{Binding Find}" />
			      </TextBox.InputBindings>
			    </TextBox>
			    <Menu Grid.Column="2" Margin="4,0,0,0" VerticalAlignment="Center">
			      <MenuItem x:Name="QuickInsertMenu" Header="..." ItemsSource="{Binding QuickInserts}">
			        <MenuItem.ItemContainerStyle>
			          <Style TargetType="MenuItem">
			            <Setter Property="Header" Value="{Binding Label}" />
			            <Setter Property="Command" Value="{Binding DataContext.InsertIntoPattern, RelativeSource={RelativeSource AncestorType=Menu}}" />
			            <Setter Property="CommandParameter" Value="{Binding Text}" />
			          </Style>
			        </MenuItem.ItemContainerStyle>
			      </MenuItem>
			    </Menu>
			  </Grid>
			  <WrapPanel Grid.Row="1" Margin="0,0,0,4">
			    <CheckBox x:Name="IgnoreCaseBox" Content="{core:Localize RegExpTk.IgnoreCase}" IsChecked="{Binding IgnoreCase}" Margin="0,0,12,0" />
			    <CheckBox x:Name="MultilineBox" Content="{core:Localize RegExpTk.Multiline}" IsChecked="{Binding Multiline}" Margin="0,0,12,0" />
			    <CheckBox x:Name="ReplaceBox" Content="{core:Localize RegExpTk.Replace}" IsChecked="{Binding Replace}" />
			  </WrapPanel>
			  <Grid Grid.Row="2" Margin="0,0,0,4">
			    <Grid.ColumnDefinitions>
			      <ColumnDefinition Width="Auto" />
			      <ColumnDefinition Width="*" />
			    </Grid.ColumnDefinitions>
			    <Label Grid.Column="0" Content="{core:Localize RegExpTk.ReplaceWith}" Margin="0,0,4,0" VerticalContentAlignment="Center" />
			    <TextBox Grid.Column="1" x:Name="ReplacementBox" Text="{Binding Replacement, UpdateSourceTrigger=PropertyChanged}" IsEnabled="{Binding Replace}" />
			  </Grid>
			  <TextBox Grid.Row="3" x:Name="InputBox" Text="{Binding Input, UpdateSourceTrigger=PropertyChanged}"
			           AcceptsReturn="True" AcceptsTab="True" VerticalScrollBarVisibility="Auto" MinHeight="60" Margin="0,0,0,4" />
			  <Grid Grid.Row="4" Margin="0,0,0,4">
			    <Grid.ColumnDefinitions>
			      <ColumnDefinition Width="Auto" />
			      <ColumnDefinition Width="*" />
			      <ColumnDefinition Width="Auto" />
			    </Grid.ColumnDefinitions>
			    <Button Grid.Column="0" x:Name="FindButton" Content="{core:Localize RegExpTk.Find}" MinWidth="80" Height="24" Command="{Binding Find}" />
			    <Button Grid.Column="2" x:Name="ShowGroupsButton" Content="{core:Localize RegExpTk.ShowGroups}" MinWidth="100" Height="24"
			            Command="{Binding ShowGroups}" CommandParameter="{Binding SelectedItem, ElementName=MatchList}" />
			  </Grid>
			  <TextBox Grid.Row="5" x:Name="ReplaceResultBox" Text="{Binding ReplaceResult, Mode=OneWay}" IsReadOnly="True"
			           IsEnabled="{Binding Replace}" AcceptsReturn="True" VerticalScrollBarVisibility="Auto" MinHeight="40" Margin="0,0,0,4" />
			  <ListView Grid.Row="6" x:Name="MatchList" ItemsSource="{Binding Matches}" SelectionMode="Single" Margin="0,0,0,4">
			    <ListView.InputBindings>
			      <MouseBinding MouseAction="LeftDoubleClick" Command="{Binding ShowGroups}" CommandParameter="{Binding SelectedItem, ElementName=MatchList}" />
			    </ListView.InputBindings>
			    <ListView.View>
			      <GridView>
			        <GridViewColumn Header="{core:Localize RegExpTk.Value}" Width="200" DisplayMemberBinding="{Binding Value}" />
			        <GridViewColumn Header="{core:Localize RegExpTk.Index}" Width="80" DisplayMemberBinding="{Binding Index}" />
			        <GridViewColumn Header="{core:Localize RegExpTk.End}" Width="80" DisplayMemberBinding="{Binding End}" />
			        <GridViewColumn Header="{core:Localize RegExpTk.Length}" Width="80" DisplayMemberBinding="{Binding Length}" />
			        <GridViewColumn Header="{core:Localize RegExpTk.Groups}" Width="80" DisplayMemberBinding="{Binding GroupCount}" />
			      </GridView>
			    </ListView.View>
			  </ListView>
			  <StatusBar Grid.Row="7">
			    <StatusBarItem>
			      <!-- {core:Localize} is a binding, which TargetNullValue cannot hold: a style trigger shows "Ready" instead. -->
			      <TextBlock x:Name="StatusText">
			        <TextBlock.Style>
			          <Style TargetType="TextBlock">
			            <Setter Property="Text" Value="{Binding Status}" />
			            <Style.Triggers>
			              <DataTrigger Binding="{Binding Status}" Value="{x:Null}">
			                <Setter Property="Text" Value="{core:Localize RegExpTk.Ready}" />
			              </DataTrigger>
			            </Style.Triggers>
			          </Style>
			        </TextBlock.Style>
			      </TextBlock>
			    </StatusBarItem>
			  </StatusBar>
			</Grid>
			""";

		internal const string GroupsXaml = """
			<ListView xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			          xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			          xmlns:core="http://icsharpcode.net/sharpdevelop/core"
			          x:Name="GroupList" ItemsSource="{Binding Groups}" Margin="6" MinWidth="480" MinHeight="200">
			  <ListView.View>
			    <GridView>
			      <GridViewColumn Header="{core:Localize RegExpTk.Value}" Width="250" DisplayMemberBinding="{Binding Value}" />
			      <GridViewColumn Header="{core:Localize RegExpTk.Index}" Width="80" DisplayMemberBinding="{Binding Index}" />
			      <GridViewColumn Header="{core:Localize RegExpTk.End}" Width="80" DisplayMemberBinding="{Binding End}" />
			      <GridViewColumn Header="{core:Localize RegExpTk.Length}" Width="80" DisplayMemberBinding="{Binding Length}" />
			    </GridView>
			  </ListView.View>
			</ListView>
			""";
	}

	/// <summary>The toolkit's data context; all logic is <see cref="RegexToolkitEvaluator"/>.</summary>
	public sealed class RegExpTkData : NotifyPropertyChangedObject
	{
		string pattern = "", input = "", replacement = "", replaceResult = "";
		string? status;
		bool ignoreCase, multiline, replace;

		public RegExpTkData()
		{
			Find = new AsyncCommand((_, _) => {
				RunFind();
				return Task.CompletedTask;
			});
			ShowGroups = new AsyncCommand((parameter, _) => parameter is MatchRow match && ShowGroupsRequested != null
				? ShowGroupsRequested(match) : Task.CompletedTask) { CanExecute = false };
			InsertIntoPattern = new AsyncCommand((parameter, _) => {
				if (parameter is string text)
					Pattern += text;
				return Task.CompletedTask;
			});
		}

		/// <summary>Shows a match's groups; set by the tool window.</summary>
		internal Func<MatchRow, Task>? ShowGroupsRequested;

		public AsyncCommand Find { get; }
		/// <summary>Takes the selected <see cref="MatchRow"/>; enabled while there are matches.</summary>
		public AsyncCommand ShowGroups { get; }
		/// <summary>Appends a quick-insert text (its parameter) to the pattern.</summary>
		public AsyncCommand InsertIntoPattern { get; }

		public ObservableCollection<QuickInsertRow> QuickInserts { get; } = new(RegexQuickInsert.Items.Select(i => new QuickInsertRow(i.Name + "  " + i.Text, i.Text)));
		public ObservableCollection<MatchRow> Matches { get; } = new();

		public string Pattern { get => pattern; set => SetProperty(ref pattern, value); }
		public string Input { get => input; set => SetProperty(ref input, value); }
		public string Replacement { get => replacement; set => SetProperty(ref replacement, value); }
		public bool IgnoreCase { get => ignoreCase; set => SetProperty(ref ignoreCase, value); }
		public bool Multiline { get => multiline; set => SetProperty(ref multiline, value); }
		public bool Replace { get => replace; set => SetProperty(ref replace, value); }
		public string ReplaceResult { get => replaceResult; private set => SetProperty(ref replaceResult, value); }
		/// <summary>The match count or the pattern's error; null before the first search.</summary>
		public string? Status { get => status; private set => SetProperty(ref status, value); }

		internal void RunFind()
		{
			Matches.Clear();
			ShowGroups.CanExecute = false;
			if (string.IsNullOrEmpty(Pattern))
				return;
			RegexToolkitResult result = RegexToolkitEvaluator.Evaluate(Pattern, Input, Replacement, new RegexToolkitOptions(IgnoreCase, Multiline, Singleline: false));
			if (result.ErrorMessage != null) {
				Status = result.ErrorMessage;
				return;
			}
			foreach (RegexToolkitMatch match in result.Matches)
				Matches.Add(new MatchRow(match));
			if (Replace)
				ReplaceResult = result.ReplacementResult;
			Status = Matches.Count + (Matches.Count == 1 ? " match" : " matches");
			ShowGroups.CanExecute = Matches.Count > 0;
		}
	}

	/// <summary>A row of the matches list. Rows are objects (not records) so the IDE binds to their properties.</summary>
	public sealed class MatchRow : NotifyPropertyChangedObject
	{
		internal MatchRow(RegexToolkitMatch match) => Match = match;

		internal RegexToolkitMatch Match { get; }
		public string Value => Match.Value;
		public int Index => Match.Index;
		public int End => Match.End;
		public int Length => Match.Length;
		public int GroupCount => Match.Groups.Count;
	}

	public sealed class QuickInsertRow : NotifyPropertyChangedObject
	{
		internal QuickInsertRow(string label, string text) => (Label, Text) = (label, text);

		public string Label { get; }
		public string Text { get; }
	}

	public sealed class GroupsData : NotifyPropertyChangedObject
	{
		internal GroupsData(MatchRow match)
			=> Groups = new(match.Match.Groups.Select(g => new GroupRow(g)));

		public ObservableCollection<GroupRow> Groups { get; }
	}

	public sealed class GroupRow : NotifyPropertyChangedObject
	{
		internal GroupRow(RegexToolkitGroup group) => Group = group;

		RegexToolkitGroup Group { get; }
		public string Value => Group.Value;
		public int Index => Group.Index;
		public int End => Group.Index < 0 ? -1 : Group.Index + Group.Length;
		public int Length => Group.Length;
	}
}
