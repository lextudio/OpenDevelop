using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.StartPage
{
	[Contribution]
	public sealed class StartPageExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.StartPage", new Version(1, 0), "Georg Brandl", "OpenDevelop Start Page", "Visual Studio-style Start Page for OpenDevelop"),
		};
	}

	/// <summary>View &gt; Start Page; the IDE also runs it at startup when it opens no solution or file.</summary>
	[Contribution]
	public sealed class ShowStartPageCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.ViewMenu.ShowStartPage}") {
			Placements = [CommandPlacement.KnownPlacements.ViewMenu],
			Icon = "Icons.16x16.BrowserHome",
			RunWhenNothingIsLoaded = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> Extensibility.Shell().ShowToolWindowAsync<StartPageToolWindow>(activate: true, cancellationToken);
	}

	/// <summary>
	/// The page: product version, recent solutions (open one, open its folder, forget it), Open and New Solution, and
	/// the copyright notice. It closes itself as soon as a solution starts to open, as in Visual Studio.
	/// </summary>
	[Contribution]
	public sealed class StartPageToolWindow : ToolWindow, ISolutionEventsListener
	{
		IDisposable? solutionEvents;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("${res:StartPage.StartPageContentName}") {
			Placement = ToolWindowPlacement.DocumentWell,
		};

		public override async Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			solutionEvents ??= await Extensibility.Workspaces().SubscribeAsync(this, cancellationToken);
			ProductInfo product = await Extensibility.Shell().GetProductInfoAsync(cancellationToken);
			var data = new StartPageData(Extensibility, product);
			await data.RefreshAsync(cancellationToken);
			return new RemoteUserControl(data, Xaml);
		}

		Task ISolutionEventsListener.OpeningAsync(SolutionEventArgs e, CancellationToken cancellationToken) => CloseAsync(cancellationToken);

		// A project file opens without a background load, so only this event comes.
		Task ISolutionEventsListener.OpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => CloseAsync(cancellationToken);

		Task CloseAsync(CancellationToken cancellationToken)
			=> Extensibility.Shell().CloseToolWindowAsync(typeof(StartPageToolWindow).FullName!, cancellationToken);

		public override void Dispose()
		{
			solutionEvents?.Dispose();
			solutionEvents = null;
			base.Dispose();
		}

		internal const string Xaml = """
			<ScrollViewer xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			              xmlns:core="http://icsharpcode.net/sharpdevelop/core"
			              VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled"
			              Background="{DynamicResource {x:Static SystemColors.WindowBrushKey}}">
			  <Grid MinWidth="200">
			    <Grid.RowDefinitions>
			      <RowDefinition Height="Auto" />
			      <RowDefinition Height="*" />
			      <RowDefinition Height="Auto" />
			    </Grid.RowDefinitions>
			    <Border Grid.Row="0" Height="72" Margin="0,0,0,4" Background="{DynamicResource ToolWindowBackground}"
			            BorderBrush="{DynamicResource Border}" BorderThickness="0,0,0,1">
			      <DockPanel LastChildFill="False">
			        <Image x:Name="LogoImage" DockPanel.Dock="Left" Width="56" Height="56" Margin="16,0,12,0" VerticalAlignment="Center"
			               Source="{Binding Logo}" RenderOptions.BitmapScalingMode="HighQuality" />
			        <StackPanel DockPanel.Dock="Left" VerticalAlignment="Center">
			          <TextBlock FontSize="24" Foreground="{DynamicResource Foreground}"><Run Text="Open" /><Run Text="Develop" FontWeight="Bold" Foreground="{DynamicResource Selection}" /></TextBlock>
			          <TextBlock Text="The .NET Workbench" Foreground="{DynamicResource MutedForeground}" />
			        </StackPanel>
			        <TextBlock x:Name="VersionText" DockPanel.Dock="Right" VerticalAlignment="Bottom" Margin="4,4,12,8" Foreground="{DynamicResource MutedForeground}" TextTrimming="CharacterEllipsis" Text="{Binding Version}" ToolTip="{Binding Version}" />
			      </DockPanel>
			    </Border>
			    <core:SideBySidePanel Grid.Row="1">
			      <StackPanel Orientation="Vertical">
			      <Border Background="{DynamicResource Selection}" Margin="4,12,4,0" CornerRadius="15,15,0,0" Padding="15,0,15,0">
			        <TextBlock Text="{core:Localize StartPage.StartMenu.BarNameName}" FontSize="11pt" FontWeight="Bold"
			                   Foreground="{DynamicResource SelectionForeground}" Margin="0,0,0,2" />
			      </Border>
			      <Border Background="{DynamicResource ToolWindowBackground}" Margin="4,0,4,4" CornerRadius="0,0,15,15" Padding="15">
			        <StackPanel Orientation="Vertical">
			          <ListView x:Name="RecentList" ItemsSource="{Binding Recent}" SelectionMode="Single" Margin="0,0,0,12"
			                    Background="{DynamicResource WindowBackground}" Foreground="{DynamicResource Foreground}" BorderBrush="{DynamicResource Border}"
			                    HorizontalContentAlignment="Stretch" ScrollViewer.HorizontalScrollBarVisibility="Disabled">
			            <ListView.Style>
			              <Style TargetType="ListView">
			                <Style.Triggers>
			                  <DataTrigger Binding="{Binding HasRecent}" Value="False">
			                    <Setter Property="Visibility" Value="Collapsed" />
			                  </DataTrigger>
			                </Style.Triggers>
			              </Style>
			            </ListView.Style>
			            <ListView.InputBindings>
			              <MouseBinding MouseAction="LeftDoubleClick" Command="{Binding Open}" CommandParameter="{Binding SelectedItem, ElementName=RecentList}" />
			              <KeyBinding Key="Enter" Command="{Binding Open}" CommandParameter="{Binding SelectedItem, ElementName=RecentList}" />
			            </ListView.InputBindings>
			            <ListView.ContextMenu>
			              <ContextMenu>
			                <MenuItem x:Name="OpenFolderItem" Header="{core:Localize OpenFileTabEventHandler.FileContainingFolderInExplorer}"
			                          Command="{Binding OpenFolder}" CommandParameter="{Binding PlacementTarget.SelectedItem, RelativeSource={RelativeSource AncestorType=ContextMenu}}" />
			                <MenuItem x:Name="RemoveItem" Header="{core:Localize StartPage.StartMenu.RemoveRecentProject}"
			                          Command="{Binding Remove}" CommandParameter="{Binding PlacementTarget.SelectedItem, RelativeSource={RelativeSource AncestorType=ContextMenu}}" />
			              </ContextMenu>
			            </ListView.ContextMenu>
			            <!-- Each row fills the width; a long path is cut. The name is a link that opens the solution on one click, as
			                 before the port. A double-click MouseBinding on the ListView alone never fires: the ListViewItem handles
			                 the mouse-down. -->
			            <ListView.ItemTemplate>
			              <DataTemplate>
			                <Grid Margin="0,3">
			                  <Grid.ColumnDefinitions>
			                    <ColumnDefinition Width="*" />
			                    <ColumnDefinition Width="Auto" />
			                  </Grid.ColumnDefinitions>
			                  <Grid.RowDefinitions>
			                    <RowDefinition Height="Auto" />
			                    <RowDefinition Height="Auto" />
			                  </Grid.RowDefinitions>
			                  <Button x:Name="OpenRecentLink" Content="{Binding Name}" Cursor="Hand" HorizontalAlignment="Left"
			                          Command="{Binding DataContext.Open, RelativeSource={RelativeSource AncestorType=ListView}}"
			                          CommandParameter="{Binding}">
			                    <Button.Template>
			                      <ControlTemplate TargetType="Button">
			                        <TextBlock x:Name="LinkText" Text="{TemplateBinding Content}" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"
			                                   Foreground="{DynamicResource Selection}" />
			                        <ControlTemplate.Triggers>
			                          <!-- Without the keyboard the selected row is gray, and the name keeps its color. -->
			                          <MultiDataTrigger>
			                            <MultiDataTrigger.Conditions>
			                              <Condition Binding="{Binding IsSelected, RelativeSource={RelativeSource AncestorType=ListViewItem}}" Value="True" />
			                              <Condition Binding="{Binding Path=(Selector.IsSelectionActive), RelativeSource={RelativeSource AncestorType=ListViewItem}}" Value="True" />
			                            </MultiDataTrigger.Conditions>
			                            <Setter TargetName="LinkText" Property="Foreground" Value="{DynamicResource SelectionForeground}" />
			                          </MultiDataTrigger>
			                        </ControlTemplate.Triggers>
			                      </ControlTemplate>
			                    </Button.Template>
			                  </Button>
			                  <TextBlock Grid.Column="1" Text="{Binding LastModification}" ToolTip="{core:Localize StartPage.StartMenu.ModifiedTable}" Margin="12,0,0,0" />
			                  <TextBlock Grid.Row="1" Grid.ColumnSpan="2" Text="{Binding Path}" ToolTip="{Binding Path}" TextTrimming="CharacterEllipsis" Margin="0,2,0,0" Opacity="0.75" />
			                </Grid>
			              </DataTemplate>
			            </ListView.ItemTemplate>
			          </ListView>
			          <WrapPanel Margin="0,0,0,-8">
			            <Button x:Name="OpenSolutionButton" Style="{x:Static core:GlobalStyles.ButtonStyle}"
			                    Content="{core:Localize StartPage.StartMenu.OpenCombineButton}" Command="{Binding OpenSolution}" Margin="0,0,8,8" />
			            <Button x:Name="NewSolutionButton" Style="{x:Static core:GlobalStyles.ButtonStyle}"
			                    Content="{core:Localize StartPage.StartMenu.NewCombineButton}" Command="{Binding NewSolution}" Margin="0,0,8,8" />
			            <core:AddInSlot Place="StartPage" Margin="-8,0,0,8" />
			          </WrapPanel>
			        </StackPanel>
			      </Border>
			      </StackPanel>
			      <core:WalkthroughCards x:Name="WalkthroughCards" />
			    </core:SideBySidePanel>
			    <TextBlock Grid.Row="2" Background="{DynamicResource Selection}" Foreground="{DynamicResource SelectionForeground}" Padding="4,0,4,0" TextWrapping="WrapWithOverflow">
			      <Run Text="{core:Localize StartPage.CopyrightLabel}" /><Run Text=" " /><Run Text="{Binding Copyright, Mode=OneWay}" /><Run Text=" " /><Run Text="{core:Localize StartPage.License}" />
			    </TextBlock>
			  </Grid>
			</ScrollViewer>
			""";
	}

	/// <summary>The page's data context.</summary>
	public sealed class StartPageData : NotifyPropertyChangedObject
	{
		readonly OpenDevelopExtensibility extensibility;
		bool hasRecent;

		internal StartPageData(OpenDevelopExtensibility extensibility, ProductInfo product)
		{
			this.extensibility = extensibility;
			Version = product.Name + " " + product.Version;
			Copyright = product.Copyright;
			Open = new AsyncCommand(async (parameter, ct) => {
				if (parameter is RecentRow row)
					await extensibility.Workspaces().OpenSolutionAsync(row.Path, ct);
			});
			OpenFolder = new AsyncCommand((parameter, _) => {
				if (parameter is RecentRow row)
					OpenFolderInFileManager(System.IO.Path.GetDirectoryName(row.Path)!);
				return Task.CompletedTask;
			});
			Remove = new AsyncCommand(async (parameter, ct) => {
				if (parameter is RecentRow row) {
					await extensibility.Workspaces().RemoveRecentSolutionAsync(row.Path, ct);
					await RefreshAsync(ct);
				}
			});
			OpenSolution = new AsyncCommand((_, ct) => extensibility.Shell().ExecuteCommandAsync(IdeCommand.OpenSolution, ct));
			NewSolution = new AsyncCommand((_, ct) => extensibility.Shell().ExecuteCommandAsync(IdeCommand.NewSolution, ct));
		}

		/// <summary>
		/// The banner's logo as a file URI, which the IDE (on the same machine) loads as an image source. Not a plain path: on
		/// macOS and Linux "/Users/..." would be taken as a relative URI into the IDE's own resources.
		/// </summary>
		public string Logo { get; } = new Uri(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(StartPageData).Assembly.Location)!, "Resources", "opendevelop.png")).AbsoluteUri;
		public string Version { get; }
		public string Copyright { get; }
		public ObservableCollection<RecentRow> Recent { get; } = new();
		/// <summary>Whether any recent solution still exists; the list is hidden otherwise.</summary>
		public bool HasRecent { get => hasRecent; private set => SetProperty(ref hasRecent, value); }

		/// <summary>Opens the <see cref="RecentRow"/> parameter.</summary>
		public AsyncCommand Open { get; }
		/// <summary>Opens the folder of the <see cref="RecentRow"/> parameter in the system file manager.</summary>
		public AsyncCommand OpenFolder { get; }
		/// <summary>Removes the <see cref="RecentRow"/> parameter from the recent list.</summary>
		public AsyncCommand Remove { get; }
		public AsyncCommand OpenSolution { get; }
		public AsyncCommand NewSolution { get; }

		/// <summary>Lists the recent solutions that still exist, in the IDE's recent order.</summary>
		internal async Task RefreshAsync(CancellationToken cancellationToken)
		{
			var paths = await extensibility.Workspaces().GetRecentSolutionsAsync(cancellationToken);
			RecentRow[] rows = await Task.Run(() => paths.Select(p => new FileInfo(p)).Where(f => f.Exists)
				.Select(f => new RecentRow(System.IO.Path.GetFileNameWithoutExtension(f.FullName), f.LastWriteTime.ToShortDateString(), f.FullName))
				.ToArray(), cancellationToken);
			Recent.Clear();
			foreach (RecentRow row in rows)
				Recent.Add(row);
			HasRecent = Recent.Count > 0;
		}

		static void OpenFolderInFileManager(string folder)
		{
			string fileManager = OperatingSystem.IsWindows() ? "explorer" : OperatingSystem.IsMacOS() ? "open" : "xdg-open";
			var start = new ProcessStartInfo(fileManager) { UseShellExecute = false };
			start.ArgumentList.Add(folder);
			Process.Start(start)?.Dispose();
		}
	}

	/// <summary>A recent solution. Rows are objects (not records) so the IDE binds to their properties.</summary>
	public sealed class RecentRow : NotifyPropertyChangedObject
	{
		internal RecentRow(string name, string lastModification, string path)
			=> (Name, LastModification, Path) = (name, lastModification, path);

		public string Name { get; }
		public string LastModification { get; }
		public string Path { get; }
	}
}
