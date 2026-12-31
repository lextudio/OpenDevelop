using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.Translations;

/// <summary>
/// The gettext translation workflow, written against OpenDevelop.Extensibility. It runs in the IDE process: its .po
/// language service is an in-process <see cref="ILanguageService"/> on the IDE's registry, and Update Translations reads
/// the project's items.
/// </summary>
[Contribution]
public sealed class TranslationsExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("ICSharpCode.Translations", new Version(1, 0), "LeXtudio", "Translations",
			"gettext translation workflow shared by the designers: extract translatable strings into a .pot template and merge it into each .po."),
		RequiresInProcessHosting = true,
	};

	/// <summary>gettext catalogues: highlighted, and served by <see cref="PoLanguageService"/> (problems, hover, completion,
	/// outline, references). Completion also opens on '#,' flags, a quote inside msgstr and digits.</summary>
	[Contribution]
	public static FileType Catalogues { get; } = new("Po", "gettext Catalogues", ".po", ".pot") {
		UsesLanguageServer = true,
		CompletionTriggerCharacters = ", \"-[0123456789",
	};
}

/// <summary>At startup: gives <see cref="TranslationsService"/> the extensibility object; loading this assembly also lets
/// DevFlow find <see cref="TranslationsDevFlowActions"/>. The gettext language features come from
/// <see cref="PoLanguageServerProvider"/>.</summary>
[Contribution]
public sealed class TranslationsStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Start the Translations add-in") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		TranslationsService.Extensibility = Extensibility;
		TranslationProjects.RegisterFileList();
		TranslationProjects.ShowWhenOpened();
		return Task.CompletedTask;
	}
}

/// <summary>Tools &gt; Update Translations: regenerates the current project's .pot and merges its .po files.</summary>
[Contribution]
public sealed class UpdateTranslationsCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:Translations.Menu.Title}") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
	};

	public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		var project = await Extensibility.Workspaces().GetActiveProjectAsync(context, cancellationToken);
		var result = await Task.Run(() => TranslationsService.Update(project), cancellationToken);
		string message = result == null ? StringParser.Parse("${res:Translator.Update.NoProject}")
			: result.StringCount == 0 ? StringParser.Parse("${res:Translator.Update.NoStrings}")
			: StringParser.Format("${res:Translator.Update.Done}", result.StringCount, Path.GetFileName(result.PotPath), result.UpdatedCatalogs.Count);
		await Extensibility.Shell().ShowPromptAsync(message, PromptOptions.OK, cancellationToken);
	}
}

/// <summary>
/// The translator: a Translator tab beside the source of a <c>.po</c> file, or of a culture <c>.resx</c> (<c>Form1.fr.resx</c>)
/// or <c>fr/string-resources.json</c> translated against its neutral file (<c>Form1.resx</c>, <c>string-resources.json</c>): a filter and search box, one row per entry and the progress line.
/// </summary>
[Contribution]
public sealed class TranslatorEditor : DocumentEditor
{
	public override DocumentEditorConfiguration DocumentEditorConfiguration => new("${res:Translator.Title}", ".po", ".resx", ".json") {
		Secondary = true,
		// Only culture resource files have a neutral file to translate against; the model checks the culture itself.
		FileNamePattern = @"(?i)(\.po|\.[a-z]{2,3}(-[a-z0-9]+)*\.resx|[\\/][a-z]{2,3}(-[a-z0-9]+)*[\\/]string-resources\.json)$",
	};

	public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		=> Task.FromResult<RemoteUserControl>(new TranslatorControl(new TranslatorEditorModel { Extensibility = Extensibility }, Localize(Xaml)));

	sealed class TranslatorControl(TranslatorEditorModel model, string xaml) : RemoteUserControl(model, xaml)
	{
		// The IDE makes the view from the markup, so the grid is looked up once it is shown.
		public override Task ControlLoadedAsync(CancellationToken cancellationToken)
		{
			System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => {
				var root = SD.Workbench.ViewContentCollection.SelectMany(v => v.WorkbenchWindow?.ViewContents ?? []).OfType<ExtensionEditorView>()
					.Select(v => v.Content.Root).FirstOrDefault(r => r?.DataContext == model);
				if (root?.FindName("TranslatorGrid") is System.Windows.Controls.DataGrid grid) CellTextEditing.Attach(grid);
			});
			return Task.CompletedTask;
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing) model.Dispose();
			base.Dispose(disposing);
		}
	}

	/// <summary>The markup with its <c>${res:...}</c> texts in the language of the IDE.</summary>
	internal static string Localize(string xaml)
		=> Regex.Replace(xaml, @"\$\{res:[^}]+\}", match => SecurityElement.Escape(StringParser.Parse(match.Value)));

	// The proxy carries the data context to the columns, which are not in the visual tree. TranslationProjectView puts its parts
	// in the place of the comments that begin with "project:".
	internal const string Xaml = """
		<DockPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		           xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
		           xmlns:t="clr-namespace:ICSharpCode.Translations;assembly=ICSharpCode.Translations"
		           xmlns:core="http://icsharpcode.net/sharpdevelop/core"
		           Background="{DynamicResource ToolWindowBackground}" TextElement.Foreground="{DynamicResource {x:Static SystemColors.ControlTextBrushKey}}">
		  <DockPanel.Resources>
		    <!-- A 16x16 icon; its text is the tool tip, and the name for a screen reader. -->
		    <Style x:Key="IconButton" TargetType="{x:Type ButtonBase}">
		      <Setter Property="Padding" Value="3" />
		      <Setter Property="Background" Value="Transparent" />
		      <Setter Property="BorderBrush" Value="Transparent" />
		      <Setter Property="Margin" Value="1,0,1,0" />
		      <Setter Property="Foreground" Value="{DynamicResource {x:Static SystemColors.ControlTextBrushKey}}" />
		      <Setter Property="VerticalAlignment" Value="Center" />
		      <Setter Property="AutomationProperties.Name" Value="{Binding ToolTip, RelativeSource={RelativeSource Self}}" />
		      <Setter Property="ToolTipService.ShowOnDisabled" Value="True" />
		      <!-- The usual hover and disabled looks are light in every theme, and hide the icon in a dark one. -->
		      <Setter Property="Template">
		        <Setter.Value>
		          <ControlTemplate TargetType="{x:Type ButtonBase}">
		            <Border x:Name="Frame" Background="Transparent" BorderBrush="Transparent" BorderThickness="1" Padding="{TemplateBinding Padding}">
		              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
		            </Border>
		            <ControlTemplate.Triggers>
		              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Frame" Property="Background" Value="{DynamicResource ToolBarHoverBackground}" /></Trigger>
		              <Trigger Property="IsPressed" Value="True"><Setter TargetName="Frame" Property="Background" Value="#60808080" /></Trigger>
		            </ControlTemplate.Triggers>
		          </ControlTemplate>
		        </Setter.Value>
		      </Setter>
		      <Style.Triggers>
		        <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.55" /></Trigger>
		      </Style.Triggers>
		    </Style>
		    <!-- The usual pressed look is light in every theme, and hides the icon in a dark one. -->
		    <Style x:Key="IconToggle" TargetType="{x:Type ToggleButton}" BasedOn="{StaticResource IconButton}">
		      <Setter Property="Template">
		        <Setter.Value>
		          <ControlTemplate TargetType="{x:Type ToggleButton}">
		            <Border x:Name="Frame" Background="Transparent" BorderBrush="Transparent" BorderThickness="1" Padding="{TemplateBinding Padding}">
		              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
		            </Border>
		            <ControlTemplate.Triggers>
		              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Frame" Property="Background" Value="{DynamicResource ToolBarHoverBackground}" /></Trigger>
		              <Trigger Property="IsChecked" Value="True">
		                <Setter TargetName="Frame" Property="Background" Value="{DynamicResource ToolBarCheckedBackground}" />
		                <Setter TargetName="Frame" Property="BorderBrush" Value="{DynamicResource ToolBarCheckedBorder}" />
		              </Trigger>
		            </ControlTemplate.Triggers>
		          </ControlTemplate>
		        </Setter.Value>
		      </Setter>
		    </Style>
		    <Style x:Key="Icon" TargetType="{x:Type Image}">
		      <Setter Property="Width" Value="16" />
		      <Setter Property="Height" Value="16" />
		    </Style>
		    <!-- The one button that is pressed for every entry. White on this green is readable in every theme. -->
		    <Style x:Key="MainButton" TargetType="{x:Type ButtonBase}" BasedOn="{StaticResource IconButton}">
		      <Setter Property="Padding" Value="10,3,10,4" />
		      <Setter Property="Foreground" Value="White" />
		      <Setter Property="Template">
		        <Setter.Value>
		          <ControlTemplate TargetType="{x:Type ButtonBase}">
		            <Border x:Name="Frame" Background="#FF2E7D32" CornerRadius="3" Padding="{TemplateBinding Padding}">
		              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
		            </Border>
		            <ControlTemplate.Triggers>
		              <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Frame" Property="Background" Value="#FF276B2B" /></Trigger>
		              <Trigger Property="IsPressed" Value="True"><Setter TargetName="Frame" Property="Background" Value="#FF1B5E20" /></Trigger>
		            </ControlTemplate.Triggers>
		          </ControlTemplate>
		        </Setter.Value>
		      </Setter>
		    </Style>
		    <!-- The text beside the icon of a button. -->
		    <Style x:Key="Caption" TargetType="{x:Type TextBlock}">
		      <Setter Property="Margin" Value="4,0,2,0" />
		      <Setter Property="VerticalAlignment" Value="Center" />
		    </Style>
		    <!-- A coloured label. The tint is translucent and the text has the usual colour, so that it is readable in every theme. -->
		    <Style x:Key="Label" TargetType="{x:Type Border}">
		      <Setter Property="CornerRadius" Value="3" />
		      <Setter Property="BorderThickness" Value="1" />
		      <Setter Property="Padding" Value="5,0,5,1" />
		      <Setter Property="Margin" Value="4,2,4,2" />
		      <Setter Property="HorizontalAlignment" Value="Left" />
		      <Setter Property="VerticalAlignment" Value="Top" />
		      <Setter Property="Background" Value="#20808080" />
		      <Setter Property="BorderBrush" Value="#50808080" />
		    </Style>
		    <!-- What is wrong with a translation; quieter when somebody has reviewed it all the same. -->
		    <Style x:Key="ProblemText" TargetType="{x:Type TextBlock}">
		      <Setter Property="Foreground" Value="{DynamicResource ErrorForeground}" />
		      <Setter Property="TextWrapping" Value="Wrap" />
		      <Style.Triggers>
		        <MultiDataTrigger>
		          <MultiDataTrigger.Conditions>
		            <Condition Binding="{Binding Level, Mode=OneWay}" Value="Done" /><Condition Binding="{Binding State, Mode=OneWay}" Value="Translated" />
		          </MultiDataTrigger.Conditions>
		          <Setter Property="Foreground" Value="{DynamicResource {x:Static SystemColors.ControlTextBrushKey}}" /><Setter Property="Opacity" Value="0.75" />
		        </MultiDataTrigger>
		      </Style.Triggers>
		    </Style>
		    <Style x:Key="StateLabel" TargetType="{x:Type Border}" BasedOn="{StaticResource Label}">
		      <Style.Triggers>
		        <DataTrigger Binding="{Binding State, Mode=OneWay}" Value="Translated"><Setter Property="Background" Value="#383399FF" /><Setter Property="BorderBrush" Value="#903399FF" /></DataTrigger>
		        <DataTrigger Binding="{Binding State, Mode=OneWay}" Value="Fuzzy"><Setter Property="Background" Value="#38E3A008" /><Setter Property="BorderBrush" Value="#90E3A008" /></DataTrigger>
		        <DataTrigger Binding="{Binding State, Mode=OneWay}" Value="Untranslated"><Setter Property="Background" Value="#38E5534B" /><Setter Property="BorderBrush" Value="#90E5534B" /></DataTrigger>
		      </Style.Triggers>
		    </Style>
		    <Style x:Key="ReviewLabel" TargetType="{x:Type Border}" BasedOn="{StaticResource Label}">
		      <Style.Triggers>
		        <DataTrigger Binding="{Binding Level, Mode=OneWay}" Value="Done"><Setter Property="Background" Value="#382EA043" /><Setter Property="BorderBrush" Value="#902EA043" /></DataTrigger>
		        <DataTrigger Binding="{Binding Level, Mode=OneWay}" Value="Partly"><Setter Property="Background" Value="#38E3A008" /><Setter Property="BorderBrush" Value="#90E3A008" /></DataTrigger>
		      </Style.Triggers>
		    </Style>
		    <!-- The state and the review as one: how far the entry of a translation project has come. -->
		    <DataTemplate x:Key="WorkflowCell">
		      <Border x:Name="WorkflowLabel" Style="{StaticResource Label}" Background="#383399FF" BorderBrush="#903399FF" ToolTip="">
		        <TextBlock x:Name="WorkflowText" Text="${res:Translator.State.ToReview}" TextWrapping="WrapWithOverflow" />
		      </Border>
		      <DataTemplate.Triggers>
		        <DataTrigger Binding="{Binding Level, Mode=OneWay}" Value="Partly"><Setter TargetName="WorkflowText" Property="Text" Value="${res:Translator.Review.Partly}" /></DataTrigger>
		        <DataTrigger Binding="{Binding Level, Mode=OneWay}" Value="Done">
		          <Setter TargetName="WorkflowText" Property="Text" Value="${res:Translator.Review.Done}" />
		          <Setter TargetName="WorkflowLabel" Property="Background" Value="#382EA043" /><Setter TargetName="WorkflowLabel" Property="BorderBrush" Value="#902EA043" />
		        </DataTrigger>
		        <DataTrigger Binding="{Binding State, Mode=OneWay}" Value="Fuzzy">
		          <Setter TargetName="WorkflowText" Property="Text" Value="${res:Translator.State.Check}" />
		          <Setter TargetName="WorkflowLabel" Property="Background" Value="#38E3A008" /><Setter TargetName="WorkflowLabel" Property="BorderBrush" Value="#90E3A008" />
		        </DataTrigger>
		        <DataTrigger Binding="{Binding State, Mode=OneWay}" Value="Untranslated">
		          <Setter TargetName="WorkflowText" Property="Text" Value="${res:Translator.Untranslated}" />
		          <Setter TargetName="WorkflowLabel" Property="Background" Value="#38E5534B" /><Setter TargetName="WorkflowLabel" Property="BorderBrush" Value="#90E5534B" />
		        </DataTrigger>
		        <DataTrigger Binding="{Binding State, Mode=OneWay}" Value="Obsolete">
		          <Setter TargetName="WorkflowText" Property="Text" Value="${res:Translator.Obsolete}" />
		          <Setter TargetName="WorkflowLabel" Property="Background" Value="#20808080" /><Setter TargetName="WorkflowLabel" Property="BorderBrush" Value="#50808080" />
		        </DataTrigger>
		      </DataTemplate.Triggers>
		    </DataTemplate>
		    <Style x:Key="RelationLabel" TargetType="{x:Type Border}" BasedOn="{StaticResource Label}">
		      <Style.Triggers>
		        <DataTrigger Binding="{Binding Kind, Mode=OneWay}" Value="SameText"><Setter Property="Background" Value="#382EA043" /><Setter Property="BorderBrush" Value="#902EA043" /></DataTrigger>
		        <DataTrigger Binding="{Binding Kind, Mode=OneWay}" Value="SimilarText"><Setter Property="Background" Value="#383399FF" /><Setter Property="BorderBrush" Value="#903399FF" /></DataTrigger>
		        <DataTrigger Binding="{Binding Kind, Mode=OneWay}" Value="SameTerm"><Setter Property="Background" Value="#38A371F7" /><Setter Property="BorderBrush" Value="#90A371F7" /></DataTrigger>
		        <DataTrigger Binding="{Binding Kind, Mode=OneWay}" Value="Nearby"><Setter Property="Background" Value="#3817A2A2" /><Setter Property="BorderBrush" Value="#9017A2A2" /></DataTrigger>
		      </Style.Triggers>
		    </Style>
		  </DockPanel.Resources>
		  <FrameworkElement x:Name="ColumnSettings" DockPanel.Dock="Top" Visibility="Collapsed" />
		  <!-- What has no room between two tool windows goes into the overflow of the toolbar, the last first.
		       The boxes name the usual styles, because a toolbar gives its own to them: without a border, or light in every theme. -->
		  <ToolBarTray x:Name="MainToolBarTray" DockPanel.Dock="Top" IsLocked="True" Background="Transparent" Margin="4,2,4,2">
		    <ToolBar x:Name="MainToolBar" Background="Transparent">
		      <ComboBox x:Name="FilterBox" Style="{DynamicResource {x:Type ComboBox}}" VerticalAlignment="Center" MinWidth="120" MaxWidth="180" Margin="1,0,4,0" ItemsSource="{Binding Filters}" SelectedIndex="{Binding FilterIndex}" />
		      <!-- project: filter -->
		      <Grid Margin="1,0,4,0" VerticalAlignment="Center">
		        <TextBox x:Name="SearchBox" Width="140" Padding="20,1,2,1" VerticalContentAlignment="Center" ToolTip="${res:AddInManager2.AddInsView.Search}"
		                 AutomationProperties.Name="${res:AddInManager2.AddInsView.Search}" Text="{Binding Search, UpdateSourceTrigger=PropertyChanged}" />
		        <Image Source="{core:GetBitmap Icons.16x16.Search}" Style="{StaticResource Icon}" HorizontalAlignment="Left" Margin="3,0,0,0" Opacity="0.6" IsHitTestVisible="False" />
		      </Grid>
		      <!-- project: buttons -->
		      <Separator />
		      <!-- project: actions -->
		      <ToggleButton x:Name="ReplaceButton" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.Replace}" IsChecked="{Binding IsReplacing}">
		        <StackPanel Orientation="Horizontal">
		          <Image Source="{core:GetBitmap Icons.16x16.QuickReplace}" Style="{StaticResource Icon}" />
		          <TextBlock Text="${res:Translator.Replace}" Style="{StaticResource Caption}" />
		        </StackPanel>
		      </ToggleButton>
		      <Button x:Name="ConfirmListedButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.ConfirmListed}"
		              Command="{Binding ConfirmListed}" Visibility="{Binding ReviewVisibility}">
		        <Image Source="{core:GetBitmap Icons.16x16.Checkmark}" Style="{StaticResource Icon}" />
		      </Button>
		      <Button x:Name="GlossaryButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Glossary}"
		              Command="{Binding OpenGlossary}" Visibility="{Binding GlossaryVisibility}">
		        <Image Source="{core:GetBitmap Icons.16x16.Dictionary}" Style="{StaticResource Icon}" />
		      </Button>
		      <Button x:Name="TranslateButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Translate}"
		              Command="{Binding Translate}" Visibility="{Binding TranslateVisibility}">
		        <Image Source="{core:GetBitmap Icons.16x16.PenSparkle}" Style="{StaticResource Icon}" />
		      </Button>
		      <Button x:Name="CancelTranslateButton" Style="{StaticResource IconButton}" ToolTip="${res:Global.CancelButtonText}"
		              Command="{Binding CancelTranslate}" Visibility="{Binding CancelTranslateVisibility}">
		        <Image Source="{core:GetBitmap Icons.16x16.Stop}" Style="{StaticResource Icon}" />
		      </Button>
		      <Separator />
		      <!-- project: view -->
		      <ToggleButton x:Name="LanguagesButton" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.Languages}" IsChecked="{Binding ShowsLanguages}">
		        <Image Source="{core:GetBitmap Icons.16x16.Localize}" Style="{StaticResource Icon}" />
		      </ToggleButton>
		      <StackPanel Orientation="Horizontal" Margin="4,0,4,0" VerticalAlignment="Center">
		        <TextBlock Text="${res:Translator.Reference}" VerticalAlignment="Center" Margin="0,0,4,0" />
		        <ComboBox x:Name="ReferenceBox" VerticalAlignment="Center" MinWidth="90" ItemsSource="{Binding ReferenceNames}" SelectedIndex="{Binding ReferenceIndex}" />
		      </StackPanel>
		    </ToolBar>
		  </ToolBarTray>
		  <ToolBarTray x:Name="ReplacePanel" DockPanel.Dock="Top" IsLocked="True" Background="Transparent" Margin="4,0,4,2" Visibility="{Binding ReplaceVisibility}">
		    <ToolBar x:Name="ReplaceToolBar" Background="Transparent">
		      <TextBlock Text="${res:Translator.Replace.Find}" VerticalAlignment="Center" Margin="2,0,4,0" />
		      <TextBox x:Name="FindBox" Style="{DynamicResource {x:Type TextBox}}" VerticalAlignment="Center" Width="160" Margin="0,0,8,0" Text="{Binding Find, UpdateSourceTrigger=PropertyChanged}" />
		      <TextBlock Text="${res:Translator.Replace.With}" VerticalAlignment="Center" Margin="0,0,4,0" />
		      <TextBox x:Name="ReplaceWithBox" Style="{DynamicResource {x:Type TextBox}}" VerticalAlignment="Center" Width="160" Margin="0,0,4,0" Text="{Binding ReplaceWith, UpdateSourceTrigger=PropertyChanged}" />
		      <ToggleButton x:Name="MatchCaseBox" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.Replace.MatchCase}" IsChecked="{Binding MatchCase}">
		        <Image Source="{core:GetBitmap Icons.16x16.MatchCase}" Style="{StaticResource Icon}" />
		      </ToggleButton>
		      <Separator />
		      <Button x:Name="PreviewButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Replace.Preview}" Command="{Binding PreviewReplace}">
		        <StackPanel Orientation="Horizontal">
		          <Image Source="{core:GetBitmap Icons.16x16.Search}" Style="{StaticResource Icon}" />
		          <TextBlock Text="${res:Translator.Replace.Preview}" Style="{StaticResource Caption}" />
		        </StackPanel>
		      </Button>
		      <Button x:Name="ApplyButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Replace.Apply}"
		              Command="{Binding ApplyReplace}" IsEnabled="{Binding CanApplyReplace}">
		        <StackPanel Orientation="Horizontal">
		          <Image Source="{core:GetBitmap Icons.16x16.ReplaceAll}" Style="{StaticResource Icon}" />
		          <TextBlock Text="${res:Translator.Replace.Apply}" Style="{StaticResource Caption}" />
		        </StackPanel>
		      </Button>
		      <TextBlock x:Name="ReplaceText" Text="{Binding ReplaceMessage}" VerticalAlignment="Center" Margin="4,0,0,0" />
		    </ToolBar>
		  </ToolBarTray>
		  <TextBlock x:Name="SummaryText" DockPanel.Dock="Bottom" Margin="8,4,8,4" Text="{Binding Summary}" />
		  <TextBlock x:Name="TranslateText" DockPanel.Dock="Bottom" Margin="8,4,8,0" TextWrapping="Wrap" Text="{Binding TranslateMessage}" Visibility="{Binding TranslateMessageVisibility}" />
		  <TextBlock x:Name="ErrorText" DockPanel.Dock="Bottom" Margin="8,4,8,4" Foreground="{DynamicResource ErrorForeground}" TextWrapping="Wrap" Text="{Binding Error}" Visibility="{Binding ErrorVisibility}" />
		  <!-- project: hint -->
		  <!-- project: panel -->
		  <Grid>
		  <!-- project: rows -->
		  <DataGrid x:Name="LanguagesGrid" AutoGenerateColumns="False" CanUserAddRows="False" CanUserDeleteRows="False" IsReadOnly="True"
		            SelectionUnit="FullRow" HeadersVisibility="Column" GridLinesVisibility="Horizontal" HorizontalGridLinesBrush="{DynamicResource Border}" ItemsSource="{Binding Languages}" Visibility="{Binding LanguagesVisibility}">
		    <DataGrid.Columns>
		      <DataGridTextColumn Header="${res:Translator.Language}" Width="*" MinWidth="170" Binding="{Binding Progress.DisplayName, Mode=OneWay}" />
		      <DataGridTemplateColumn Width="40" MinWidth="40">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><Button Style="{StaticResource IconButton}" Margin="4,2,4,2" HorizontalAlignment="Center" ToolTip="${res:Translator.Open}" Command="{Binding Open}"><Image Source="{core:GetBitmap Icons.16x16.OpenFile}" Style="{StaticResource Icon}" /></Button></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTextColumn Header="${res:Translator.Progress}" Width="80" MinWidth="80" Binding="{Binding Progress.Percent, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Translated}" Width="100" MinWidth="100" Binding="{Binding Progress.Translated, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Untranslated}" Width="100" MinWidth="100" Binding="{Binding Progress.Untranslated, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Fuzzy}" Width="100" MinWidth="100" Binding="{Binding Progress.Fuzzy, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Problems}" Width="100" MinWidth="100" Binding="{Binding Progress.Problems, Mode=OneWay}" />
		      <DataGridTextColumn Width="*" MinWidth="60" Binding="{Binding Progress.Error, Mode=OneWay}" />
		    </DataGrid.Columns>
		  </DataGrid>
		  <DataGrid x:Name="TranslatorGrid" Visibility="{Binding RowsVisibility}" AutoGenerateColumns="False" CanUserAddRows="False" CanUserDeleteRows="False"
		            SelectionUnit="FullRow" HeadersVisibility="Column" GridLinesVisibility="Horizontal" HorizontalGridLinesBrush="{DynamicResource Border}" ItemsSource="{Binding Rows}" SelectedItem="{Binding SelectedRow}">
		    <DataGrid.Columns>
		      <DataGridTemplateColumn Header="${res:MainWindow.Windows.Debug.Processes.State}" Width="88" MinWidth="88" IsReadOnly="True" SortMemberPath="StateText"
		                              Visibility="{Binding DataContext.StateVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><Border Style="{StaticResource StateLabel}"><TextBlock Text="{Binding StateText, Mode=OneWay}" TextWrapping="WrapWithOverflow" /></Border></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <!-- project: column -->
		      <DataGridTemplateColumn Width="0.7*" MinWidth="70" IsReadOnly="True" SortMemberPath="Context"
		                          Header="{Binding DataContext.ContextHeader, Source={x:Reference ColumnSettings}}"
		                          Visibility="{Binding DataContext.ContextVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Context, Mode=OneWay, Converter={x:Static t:NameConverter.Instance}}" TextWrapping="Wrap" ToolTip="{Binding Context, Mode=OneWay}" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:Translator.Source}" Width="*" MinWidth="110" IsReadOnly="True">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Source, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Width="*" MinWidth="110" IsReadOnly="True" Header="{Binding DataContext.ReferenceHeader, Source={x:Reference ColumnSettings}}"
		                              Visibility="{Binding DataContext.ReferenceVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Reference, Mode=OneWay}" TextWrapping="Wrap" Opacity="0.75" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:Translator.Translation}" Width="1.4*" MinWidth="130">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Translation, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		        <DataGridTemplateColumn.CellEditingTemplate>
		          <DataTemplate><TextBox Text="{Binding Translation, UpdateSourceTrigger=LostFocus}" TextWrapping="Wrap" AcceptsReturn="True" IsReadOnly="{Binding IsReadOnly, Mode=OneWay}" /></DataTemplate>
		        </DataGridTemplateColumn.CellEditingTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:Translator.Replace}" Width="64" MinWidth="64" Visibility="{Binding DataContext.PreviewVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><CheckBox IsChecked="{Binding IsReplacementSelected, UpdateSourceTrigger=PropertyChanged}" HorizontalAlignment="Center" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:Translator.Replace.Result}" Width="1.4*" MinWidth="130" IsReadOnly="True"
		                              Visibility="{Binding DataContext.PreviewVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate>
		            <StackPanel Margin="4,2,4,2">
		              <TextBlock Text="{Binding Replacement, Mode=OneWay}" TextWrapping="Wrap" />
		              <TextBlock Text="{Binding ReplacementProblems, Mode=OneWay}" TextWrapping="Wrap" Foreground="{DynamicResource ErrorForeground}" />
		            </StackPanel>
		          </DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:Translator.Problems}" Width="0.8*" MinWidth="100" IsReadOnly="True"
		                              Visibility="{Binding DataContext.ProblemsVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding ProblemText, Mode=OneWay}" Style="{StaticResource ProblemText}" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <core:ThemedCheckBoxColumn Header="${res:Translator.Fuzzy}" Width="56" MinWidth="56" Binding="{Binding IsFuzzy}"
		                              Visibility="{Binding DataContext.FuzzyVisibility, Source={x:Reference ColumnSettings}}" />
		      <DataGridTemplateColumn Header="${res:Translator.Accept}" Width="64" MinWidth="64"
		                              Visibility="{Binding DataContext.AcceptVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><CheckBox IsChecked="{Binding IsAccepted, UpdateSourceTrigger=PropertyChanged}" IsEnabled="{Binding CanAccept, Mode=OneWay}" HorizontalAlignment="Center" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:ResourceEditor.ResourceEdit.CommentColumn}" Width="0.8*" MinWidth="60"
		                              Visibility="{Binding DataContext.CommentVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding TranslatorComment, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		        <DataGridTemplateColumn.CellEditingTemplate>
		          <DataTemplate><TextBox Text="{Binding TranslatorComment, UpdateSourceTrigger=LostFocus}" TextWrapping="Wrap" AcceptsReturn="True" /></DataTemplate>
		        </DataGridTemplateColumn.CellEditingTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:Translator.Notes}" Width="0.8*" MinWidth="60" IsReadOnly="True"
		                              Visibility="{Binding DataContext.MoreVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Notes, Mode=OneWay}" TextWrapping="Wrap" Opacity="0.75" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		    </DataGrid.Columns>
		  </DataGrid>
		  <!-- project: below -->
		  </Grid>
		</DockPanel>
		""";
}

/// <summary>A line of the list of all languages.</summary>
public sealed class LanguageRow
{
	public LanguageRow(LanguageProgress progress, Action<LanguageProgress> open)
	{
		Progress = progress;
		Open = new AsyncCommand((_, _) => {
			open(progress);
			return Task.CompletedTask;
		});
	}

	public LanguageProgress Progress { get; }

	public AsyncCommand Open { get; }
}

/// <summary>
/// The translator's data context: the IDE gives it the file's text, it lists the <see cref="TranslatorModel"/>'s rows, and
/// any edit writes the catalogue's text back (verbatim while nothing was edited), which makes the document dirty.
/// <see cref="ProjectTranslatorModel"/> is the one over the files of a translation project.
/// </summary>
public class TranslatorEditorModel : TextDocumentModel, IDisposable
{
	static readonly TranslationFilter[] FilterValues = Enum.GetValues<TranslationFilter>().Where(f => f != TranslationFilter.NotReviewed).ToArray();
	// Listed after the filters: one entry for each kind of problem.
	static readonly TranslationProblemKind[] KindValues = (TranslationProblemKind[])Enum.GetValues(typeof(TranslationProblemKind));

	readonly TranslatorModel model = new TranslatorModel();
	bool writing;
	TranslationReviews? reviews;
	string reviewsPath = "";
	string error = "";
	int filterIndex;
	string search = "";

	public TranslatorEditorModel()
	{
		FileUtility.FileSaved += OnFileSaved;
		OpenGlossary = new AsyncCommand((_, _) => {
			OpenGlossaryFile();
			return Task.CompletedTask;
		});
		model.DescribeProblem = Describe;
		model.DescribeState = Describe;
		model.Changed += (_, _) => {
			OnEdited();
			NotifyReplace(); // typing ends a preview
			RaiseNotifyPropertyChangedEvent(nameof(Summary));
			RaiseNotifyPropertyChangedEvent(nameof(Progress));
			RaiseNotifyPropertyChangedEvent(nameof(ProblemsVisibility));
		};
		model.Reviewed += (_, _) => {
			SaveSettledReviews();
			RaiseNotifyPropertyChangedEvent(nameof(Summary));
			RaiseNotifyPropertyChangedEvent(nameof(Progress));
			RaiseNotifyPropertyChangedEvent(nameof(ProblemsVisibility));
		};
		model.ReplacementSelected += (_, _) => NotifyReplace();
		PreviewReplace = new AsyncCommand((_, _) => {
			Preview();
			return Task.CompletedTask;
		});
		ApplyReplace = new AsyncCommand((_, _) => {
			Apply();
			return Task.CompletedTask;
		});
		ConfirmListed = new AsyncCommand((_, _) => {
			model.ConfirmListed();
			return Task.CompletedTask;
		});
		Translate = new AsyncCommand((_, _) => TranslateListedAsync(ConfirmTranslateAsync));
		CancelTranslate = new AsyncCommand((_, _) => {
			translating?.Cancel();
			return Task.CompletedTask;
		});
		PropertyChanged += (_, e) => {
			if (e.PropertyName == nameof(Text) && !writing)
				Load();
		};
		Saved += (_, _) => {
			model.MarkSaved();
			SaveReviews();
		};
	}

	/// <summary>A translation was changed: gives the IDE the new text.</summary>
	protected virtual void OnEdited()
	{
		writing = true;
		try {
			Text = model.ToText();
		} finally {
			writing = false;
		}
	}

	/// <summary>Saves decisions that change no document, so that nothing else would. With unsaved edits they wait for the save.</summary>
	protected virtual void SaveSettledReviews()
	{
		if (!model.IsDirty) SaveReviews();
	}

	public virtual void Dispose()
	{
		FileUtility.FileSaved -= OnFileSaved;
		translating?.Cancel();
	}

	internal OpenDevelopExtensibility? Extensibility { get; init; }

	CancellationTokenSource? translating;
	string translateMessage = "";

	/// <summary>Translates the listed entries without a translation with the agent of the Chat add-in, after asking.</summary>
	public AsyncCommand Translate { get; }

	public AsyncCommand CancelTranslate { get; }

	// Only while an add-in offers it, so that the button is never there in vain, and only where a translation can be marked as
	// one to confirm.
	bool CanTranslate => model.SupportsFuzzy && BrokeredServiceDescriptor.Find(AddInTree.BuildItems<BrokeredServiceDescriptor>(BrokeredServiceDescriptor.Path, null, false),
		MachineTranslation.ServiceName, MachineTranslation.ServiceVersion) != null;

	public string TranslateVisibility => translating == null && CanTranslate ? "Visible" : "Collapsed";

	public string CancelTranslateVisibility => translating != null ? "Visible" : "Collapsed";

	/// <summary>How far the translation is, and then what it did.</summary>
	public string TranslateMessage {
		get => translateMessage;
		private set {
			if (SetProperty(ref translateMessage, value))
				RaiseNotifyPropertyChangedEvent(nameof(TranslateMessageVisibility));
		}
	}

	public string TranslateMessageVisibility => translateMessage.Length > 0 ? "Visible" : "Collapsed";

	Task<bool> ConfirmTranslateAsync(MachineTranslation plan, TextGenerationAgent agent, string language)
		=> Extensibility!.Shell().ShowPromptAsync(StringParser.Format("${res:Translator.Translate.Confirm}", plan.EntryCount, language,
			agent.Model.Length > 0 ? agent.Name + " (" + agent.Model + ")" : agent.Name, plan.TextCount, plan.RequestCount, plan.EstimatedTokens.ToString("N0")),
			PromptOptions.OKCancel, CancellationToken.None);

	/// <summary>Plans the translation, and makes it when <paramref name="confirm"/> agrees. Called on the main thread.</summary>
	internal async Task TranslateListedAsync(Func<MachineTranslation, TextGenerationAgent, string, Task<bool>> confirm)
	{
		string language = LanguageProgress.NameOf(model.Language.Length > 0 ? model.Language : TranslationLanguages.LanguageOf(FilePath));
		var plan = new MachineTranslation(model, language);
		Error = "";
		if (plan.EntryCount == 0) {
			TranslateMessage = StringParser.Parse("${res:Translator.Translate.Nothing}");
			return;
		}
		using var cancellation = new CancellationTokenSource();
		SetTranslating(cancellation);
		ITextGenerationService? service = null;
		string failure = "";
		bool ran = false;
		try {
			TranslateMessage = "";
			service = await Extensibility!.Services().GetServiceAsync<ITextGenerationService>(MachineTranslation.ServiceName, MachineTranslation.ServiceVersion, cancellation.Token)
				?? throw new InvalidOperationException(MachineTranslation.ServiceName);
			var agent = await service.GetAgentAsync(cancellation.Token);
			plan.Tool = agent.Model.Length > 0 ? agent.Model : agent.Name;
			if (!await confirm(plan, agent, language)) return;
			ran = true;
			ShowProgress();
			await Task.Run(() => plan.RunAsync(service.GenerateAsync, action => SD.MainThread.InvokeAsync(() => {
				action();
				ShowProgress();
			}), cancellation.Token));
		} catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
		} catch (Exception ex) {
			// Whatever the agent failed with; what it translated before stays.
			failure = ex.GetBaseException().Message;
		} finally {
			(service as IDisposable)?.Dispose();
			SD.MainThread.InvokeIfRequired(() => {
				SetTranslating(null);
				TranslateMessage = !ran ? "" : StringParser.Format("${res:Translator.Translate.Done}", plan.TranslatedCount, plan.EntryCount, plan.InputTokens.ToString("N0"), plan.OutputTokens.ToString("N0"));
				if (plan.TranslatedCount > 0) {
					// They are to be read next.
					if (model.SupportsFuzzy) FilterIndex = Array.IndexOf(FilterValues, TranslationFilter.Fuzzy);
					Refresh();
				}
				if (failure.Length > 0) Error = failure;
			});
		}

		void ShowProgress() => TranslateMessage = plan.TranslatedCount + " / " + plan.EntryCount + " \u2026";
	}

	void SetTranslating(CancellationTokenSource? value)
	{
		translating = value;
		RaiseNotifyPropertyChangedEvent(nameof(TranslateVisibility));
		RaiseNotifyPropertyChangedEvent(nameof(CancelTranslateVisibility));
	}

	// The glossary is edited in a tab of its own; what it says counts as soon as it is saved.
	void OnFileSaved(object? sender, FileNameEventArgs e)
	{
		if (!IsGlossary(e.FileName))
			return;
		SD.MainThread.InvokeIfRequired(() => {
			Error = "";
			model.CancelReplacements();
			LoadGlossary();
			Refresh();
		});
	}

	protected virtual bool IsGlossary(string path) => model.ComparesEntries && GlossaryPath.Length > 0 && FileUtility.IsEqualFileName(path, GlossaryPath);

	// The choice also counts for the files opened later: somebody who reads Simplified Chinese does so for every file.
	static string lastReference = "";
	string[] referenceFiles = [];
	int referenceIndex;
	bool showsLanguages;

	/// <summary>No reference, then the other languages of the file.</summary>
	public string[] ReferenceNames => [StringParser.Parse("${res:Translator.NoReference}"), .. Array.ConvertAll(referenceFiles, TranslationLanguages.LanguageOf)];

	public int ReferenceIndex {
		get => referenceIndex;
		set {
			// The box says -1 while its items are replaced.
			if (value < 0 || value > referenceFiles.Length || value == referenceIndex) return;
			lastReference = value == 0 ? "" : TranslationLanguages.LanguageOf(referenceFiles[value - 1]);
			ApplyReference(value);
		}
	}

	public string ReferenceHeader => referenceIndex == 0 ? "" : TranslationLanguages.LanguageOf(referenceFiles[referenceIndex - 1]);

	public string ReferenceVisibility => model.HasReference && !IsPreviewing ? "Visible" : "Collapsed";

	/// <summary>What <see cref="OpenReference"/> takes: the files of the other languages.</summary>
	protected virtual string[] FindReferences() => TranslationLanguages.FilesOf(FilePath).Where(f => !FileUtility.IsEqualFileName(f, FilePath)).ToArray();

	protected virtual TranslatorModel OpenReference(string reference) => TranslationLanguages.Open(reference);

	protected void LoadReferences()
	{
		try {
			referenceFiles = FindReferences();
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			referenceFiles = [];
		}
		RaiseNotifyPropertyChangedEvent(nameof(ReferenceNames));
		ApplyReference(Array.FindIndex(referenceFiles, f => TranslationLanguages.LanguageOf(f) == lastReference) + 1);
	}

	void ApplyReference(int index)
	{
		referenceIndex = index;
		TranslatorModel? other = null;
		try {
			if (index > 0) other = OpenReference(referenceFiles[index - 1]);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) {
			Error = ex.Message;
		}
		model.SetReference(other);
		foreach (string name in new[] { nameof(ReferenceIndex), nameof(ReferenceHeader), nameof(ReferenceVisibility) })
			RaiseNotifyPropertyChangedEvent(name);
	}

	public ObservableCollection<LanguageRow> Languages { get; } = new ObservableCollection<LanguageRow>();

	/// <summary>Whether the view lists the languages in place of the entries. They are read again each time.</summary>
	public bool ShowsLanguages {
		get => showsLanguages;
		set {
			if (!SetProperty(ref showsLanguages, value)) return;
			RaiseNotifyPropertyChangedEvent(nameof(LanguagesVisibility));
			RaiseNotifyPropertyChangedEvent(nameof(RowsVisibility));
			Languages.Clear();
			if (value) _ = LoadLanguagesAsync();
		}
	}

	public string LanguagesVisibility => showsLanguages ? "Visible" : "Collapsed";

	public string RowsVisibility => showsLanguages ? "Collapsed" : "Visible";

	/// <summary>Reads the progress of every language: this one as it is being edited, the others from their files.</summary>
	internal async Task LoadLanguagesAsync()
	{
		IReadOnlyList<LanguageProgress> progress;
		try {
			progress = await ReadLanguagesAsync();
		} catch (Exception ex) {
			SD.MainThread.InvokeIfRequired(() => Error = ex.GetBaseException().Message);
			return;
		}
		SD.MainThread.InvokeIfRequired(() => {
			Languages.Clear();
			if (!showsLanguages) return;
			foreach (var language in progress) Languages.Add(new LanguageRow(language, OpenLanguage));
		});
	}

	protected virtual Task<IReadOnlyList<LanguageProgress>> ReadLanguagesAsync()
	{
		string own = FilePath;
		var ownProgress = LanguageProgress.Of(own, model);
		return Task.Run<IReadOnlyList<LanguageProgress>>(() => TranslationLanguages.FilesOf(own).AsParallel().AsOrdered()
			.Select(f => FileUtility.IsEqualFileName(f, own) ? ownProgress : TranslationLanguages.Read(f)).ToList());
	}

	protected virtual void OpenLanguage(LanguageProgress language) => ShowTranslator(language.Path);

	/// <summary>Opens a file with its translator in front.</summary>
	internal static void ShowTranslator(string path)
	{
		var window = SD.FileService.OpenFile(FileName.Create(path))?.WorkbenchWindow;
		if (window?.ViewContents.OfType<ExtensionEditorView>().FirstOrDefault(v => v.Content.ToolWindowType == typeof(TranslatorEditor)) is { } view)
			window.SwitchView(window.ViewContents.IndexOf(view));
	}

	bool isReplacing, matchCase = true;
	string find = "", replaceWith = "";

	/// <summary>Whether the view shows the texts to find and to replace.</summary>
	public bool IsReplacing {
		get => isReplacing;
		set {
			if (!SetProperty(ref isReplacing, value)) return;
			RaiseNotifyPropertyChangedEvent(nameof(ReplaceVisibility));
			EndPreview();
		}
	}

	public string ReplaceVisibility => isReplacing ? "Visible" : "Collapsed";

	// What is previewed must be what the boxes say.
	public string Find {
		get => find;
		set { if (SetProperty(ref find, value ?? "")) EndPreview(); }
	}

	public string ReplaceWith {
		get => replaceWith;
		set { if (SetProperty(ref replaceWith, value ?? "")) EndPreview(); }
	}

	public bool MatchCase {
		get => matchCase;
		set { if (SetProperty(ref matchCase, value)) EndPreview(); }
	}

	public AsyncCommand PreviewReplace { get; }

	public AsyncCommand ApplyReplace { get; }

	public bool CanApplyReplace => model.SelectedReplacementCount > 0;

	private protected bool IsPreviewing => model.Replacements is { Count: > 0 };
	public string PreviewVisibility => IsPreviewing ? "Visible" : "Collapsed";
	/// <summary>A preview takes the room of the columns that it does not need, so that the new texts are in sight.</summary>
	public string DetailsVisibility => IsPreviewing ? "Collapsed" : "Visible";
	public virtual string StateVisibility => DetailsVisibility;

	/// <summary>Whether the list has the columns besides the state, the texts, the problems and the review.</summary>
	public virtual bool ShowsAllColumns { get => true; set { } }
	public string MoreVisibility => ShowsAllColumns && !IsPreviewing ? "Visible" : "Collapsed";

	/// <summary>How many of the previewed replacements are selected.</summary>
	public string ReplaceMessage => model.Replacements switch {
		null => "",
		{ Count: 0 } => StringParser.Parse("${res:Translator.Replace.NoMatch}"),
		var found => model.SelectedReplacementCount + " / " + found.Count
	};

	protected virtual bool KeepsCapital => false;

	/// <summary>Lists the replacements in the translations listed now, for <see cref="Apply"/>.</summary>
	internal virtual void Preview()
	{
		model.PreviewReplacements(Find, ReplaceWith, MatchCase, KeepsCapital);
		Refresh();
	}

	internal int Apply()
	{
		int count = model.ApplyReplacements();
		Refresh();
		return count;
	}

	void EndPreview()
	{
		if (model.Replacements == null) return;
		model.CancelReplacements();
		Refresh();
	}

	private protected virtual void NotifyReplace()
	{
		foreach (string name in new[] { nameof(PreviewVisibility), nameof(DetailsVisibility), nameof(StateVisibility), nameof(MoreVisibility), nameof(ContextVisibility), nameof(ReferenceVisibility), nameof(CommentVisibility), nameof(CanApplyReplace), nameof(ReplaceMessage) })
			RaiseNotifyPropertyChangedEvent(name);
	}

	string GlossaryPath => FilePath.Length == 0 ? "" : FilePath + TranslationGlossary.FileExtension;

	/// <summary>Opens the glossary of the file, which is created the first time.</summary>
	public AsyncCommand OpenGlossary { get; }

	public virtual string GlossaryVisibility => model.ComparesEntries && GlossaryPath.Length > 0 ? "Visible" : "Collapsed";

	internal void OpenGlossaryFile()
	{
		try {
			if (!File.Exists(GlossaryPath)) File.WriteAllText(GlossaryPath, TranslationGlossary.Template);
			SD.FileService.OpenFile(FileName.Create(GlossaryPath));
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			Error = ex.Message;
		}
	}

	protected virtual void LoadGlossary()
	{
		string text = "";
		try {
			if (model.ComparesEntries && File.Exists(GlossaryPath)) text = File.ReadAllText(GlossaryPath);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			Error = ex.Message;
		}
		var glossary = new TranslationGlossary(text);
		if (glossary.InvalidLines.Count > 0)
			Error = StringParser.Format("${res:Translator.GlossaryLines}", Path.GetFileName(GlossaryPath), string.Join(", ", glossary.InvalidLines));
		model.Glossary = glossary;
	}

	/// <summary>The rows' model, for the DevFlow actions.</summary>
	public TranslatorModel Model => model;

	public ObservableCollection<TranslatorRow> Rows { get; } = new ObservableCollection<TranslatorRow>();

	/// <summary>The row the user is at.</summary>
	public virtual TranslatorRow? SelectedRow { get; set; }

	// "Not reviewed" is the last one, where that is known.
	public string[] Filters { get; private protected set; } = [.. Array.ConvertAll(FilterValues, Describe),
		.. Array.ConvertAll(KindValues, kind => Describe(TranslationFilter.Problems) + ": " + Describe(new TranslationProblem(kind)))];

	/// <summary>Confirms every listed translation (<see cref="TranslatorModel.ConfirmListed"/>).</summary>
	public AsyncCommand ConfirmListed { get; }

	public int FilterIndex {
		get => filterIndex;
		set {
			if (SetProperty(ref filterIndex, Math.Clamp(value, 0, Filters.Length - 1))) {
				int kind = filterIndex - FilterValues.Length;
				model.Filter = kind < 0 ? FilterValues[filterIndex] : kind < KindValues.Length ? TranslationFilter.Problems : TranslationFilter.NotReviewed;
				model.ProblemKind = kind < 0 || kind >= KindValues.Length ? null : KindValues[kind];
				model.CancelReplacements();
				Refresh();
			}
		}
	}

	public string Search {
		get => search;
		set {
			if (SetProperty(ref search, value ?? "")) {
				model.Search = search;
				model.CancelReplacements();
				Refresh();
			}
		}
	}

	public string ContextHeader => StringParser.Parse(model.ContextHeader == "Name" ? "${res:Global.Name}" : "${res:Templates.File.Properties.ContextCategory}");

	// Only when there is a problem, so that the texts have the room otherwise.
	public string ProblemsVisibility => model.ProblemCount > 0 ? "Visible" : "Collapsed";

	public string ContextVisibility => model.HasContexts && ShowsAllColumns && !IsPreviewing ? "Visible" : "Collapsed";

	public string CommentVisibility => model.SupportsComments && ShowsAllColumns && !IsPreviewing ? "Visible" : "Collapsed";

	public string FuzzyVisibility => model.SupportsFuzzy && ShowsAllColumns ? "Visible" : "Collapsed";

	public string ReviewVisibility => model.Reviews != null ? "Visible" : "Collapsed";
	public string AcceptVisibility => model.Reviews != null && ShowsAllColumns ? "Visible" : "Collapsed";

	protected virtual string SummaryName => model.Language;
	/// <summary>How many of the listed entries still have something to do.</summary>
	public virtual string Progress => "";

	public string Summary {
		get {
			var parts = new List<string>();
			if (SummaryName.Length > 0) parts.Add(SummaryName);
			parts.Add($"{Describe(TranslationState.Translated)}: {model.TranslatedCount} / {model.Total} ({Math.Floor(model.PercentComplete):0}%)");
			Add(Describe(TranslationState.Untranslated), model.UntranslatedCount);
			Add(Describe(TranslationState.Fuzzy), model.FuzzyCount);
			Add(Describe(TranslationFilter.Problems), model.ProblemCount);
			Add(Describe(TranslationState.Obsolete), model.ObsoleteCount);
			return string.Join("  \u00B7  ", parts);

			void Add(string label, int count) { if (count > 0) parts.Add(label + ": " + count); }
		}
	}

	/// <summary>Why the file cannot be translated here; empty when it can.</summary>
	public string Error {
		get => error;
		protected set {
			if (SetProperty(ref error, value ?? ""))
				RaiseNotifyPropertyChangedEvent(nameof(ErrorVisibility));
		}
	}

	public string ErrorVisibility => error.Length > 0 ? "Visible" : "Collapsed";

	/// <summary>Shows a filter and a search text, as choosing them in the view does.</summary>
	public void Show(TranslationFilter filter, string searchText, TranslationProblemKind? kind = null)
	{
		Search = searchText ?? "";
		FilterIndex = filter == TranslationFilter.NotReviewed ? Filters.Length - 1 : kind is { } value ? FilterValues.Length + Array.IndexOf(KindValues, value) : Array.IndexOf(FilterValues, filter);
		Refresh();
	}

	static string Describe(TranslationFilter value) => StringParser.Parse(value == TranslationFilter.All
		? "${res:Dialog.Options.IDEOptions.Keyboard.Filter.All}" : "${res:Translator." + value + "}");

	static string Describe(TranslationState value) => StringParser.Parse("${res:Translator." + value + "}");

	static string Describe(TranslationProblem problem)
	{
		string text = StringParser.Parse("${res:Translator.Problem." + problem.Kind + "}");
		return problem.Detail.Length == 0 ? text : text + ": " + problem.Detail;
	}

	// A resource file is translated against its neutral file, read again on every load so a change there shows up.
	void Load()
	{
		if (ResourceFormat.CultureOf(FilePath) is { } culture) {
			string neutral = ResourceFormat.NeutralPathOf(FilePath);
			if (!File.Exists(neutral)) {
				Error = StringParser.Format("${res:Translator.NoNeutralFile}", Path.GetFileName(neutral));
				model.SetFormat(ResourceFormat.For(FilePath, ""));
			} else {
				Error = "";
				string text;
				try { text = File.ReadAllText(neutral); } catch (IOException) { text = ""; }
				model.SetFormat(ResourceFormat.For(FilePath, text, culture, LoadReviews()));
				if (JsonStringsFormat.IsStringsFile(FilePath)) {
					if (JsonStringsFormat.ErrorOf(text) is { Length: > 0 } neutralError) Error = Path.GetFileName(neutral) + ": " + neutralError;
					else if (JsonStringsFormat.ErrorOf(Text) is { Length: > 0 } error) Error = error;
				}
			}
		} else if (JsonStringsFormat.IsStringsFile(FilePath) || string.Equals(Path.GetExtension(FilePath), ".resx", StringComparison.OrdinalIgnoreCase)) {
			Error = StringParser.Parse("${res:Translator.NotACultureFile}");
			model.SetFormat(ResourceFormat.For(FilePath, ""));
		} else {
			Error = "";
			model.SetFormat(new PoFormat());
		}
		RaiseNotifyPropertyChangedEvent(nameof(TranslateVisibility));
		model.Load(Text);
		LoadGlossary();
		LoadReferences();
		Refresh();
	}

	// Decisions that wait for a save outlive a reload, which also happens on coming back from the source tab.
	TranslationReviews? LoadReviews()
	{
		string path = FilePath + TranslationReviews.FileExtension;
		if (reviews is { IsDirty: true } && reviewsPath == path)
			return reviews;
		reviewsPath = path;
		try {
			return reviews = TranslationReviews.Parse(File.Exists(path) ? File.ReadAllText(path) : "");
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) {
			// Without them the file can still be translated, and the unreadable file (a merge conflict) is not overwritten.
			Error = StringParser.Format("${res:Translator.ReviewNotRead}", Path.GetFileName(path), ex.Message);
			return reviews = null;
		}
	}

	void SaveReviews()
	{
		if (reviews is not { IsDirty: true })
			return;
		try {
			File.WriteAllText(reviewsPath, reviews.ToText());
			reviews.MarkSaved();
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			Error = StringParser.Format("${res:Translator.ReviewNotSaved}", Path.GetFileName(reviewsPath), ex.Message);
		}
	}

	/// <summary>Whether an entry that the filters let through is listed.</summary>
	protected virtual bool IsListed(TranslatorRow row) => true;

	protected void Refresh()
	{
		Rows.Clear();
		foreach (TranslatorRow row in model.Replacements is { Count: > 0 } found ? found : model.VisibleRows.Where(IsListed))
			Rows.Add(row);
		NotifyReplace();
		foreach (string name in new[] { nameof(Progress), nameof(ContextHeader), nameof(ContextVisibility), nameof(FuzzyVisibility), nameof(CommentVisibility), nameof(ProblemsVisibility), nameof(ReviewVisibility), nameof(AcceptVisibility), nameof(GlossaryVisibility), nameof(Summary) })
			RaiseNotifyPropertyChangedEvent(name);
	}
}
