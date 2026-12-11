using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices;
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

/// <summary>Registers <see cref="PoLanguageService"/> for ".po" at startup; completion, hover, diagnostics, outline and go to
/// definition all resolve it through <see cref="LanguageServiceRegistry"/>, so nothing else knows about gettext. Loading this
/// assembly also lets DevFlow find <see cref="TranslationsDevFlowActions"/>.</summary>
[Contribution]
public sealed class RegisterPoLanguageServiceCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Register the gettext language service") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
	{
		TranslationsService.Extensibility = Extensibility;
		SD.GetRequiredService<LanguageServiceRegistry>().RegisterExtension(".po", new PoLanguageService());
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
		string message = result == null ? "Select a project to update its translations."
			: result.StringCount == 0 ? "No translatable strings were found in the project."
			: $"{result.StringCount} translatable strings in {Path.GetFileName(result.PotPath)}; {result.UpdatedCatalogs.Count} .po file(s) updated.";
		await Extensibility.Shell().ShowPromptAsync(message, PromptOptions.OK, cancellationToken);
	}
}

/// <summary>
/// The translator: a Translator tab beside the source of a <c>.po</c> file, or of a culture <c>.resx</c> (<c>Form1.fr.resx</c>)
/// translated against its neutral file (<c>Form1.resx</c>): a filter and search box, one row per entry and the progress line.
/// </summary>
[Contribution]
public sealed class TranslatorEditor : DocumentEditor
{
	public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Translator", ".po", ".resx") {
		Secondary = true,
		// Only culture resource files have a neutral file to translate against; the model checks the culture itself.
		FileNamePattern = @"(?i)(\.po|\.[a-z]{2,3}(-[a-z0-9]+)*\.resx)$",
	};

	public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		=> Task.FromResult(new RemoteUserControl(new TranslatorEditorModel(), Xaml));

	// The proxy carries the data context to the columns, which are not in the visual tree.
	internal const string Xaml = """
		<DockPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		           xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
		  <FrameworkElement x:Name="ColumnSettings" DockPanel.Dock="Top" Visibility="Collapsed" />
		  <StackPanel DockPanel.Dock="Top" Orientation="Horizontal" Margin="8,6,8,6">
		    <ComboBox x:Name="FilterBox" MinWidth="140" Margin="0,0,8,0" ItemsSource="{Binding Filters}" SelectedIndex="{Binding FilterIndex}" />
		    <TextBlock Text="Search:" VerticalAlignment="Center" Margin="0,0,6,0" />
		    <TextBox x:Name="SearchBox" MinWidth="220" Text="{Binding Search, UpdateSourceTrigger=PropertyChanged}" />
		  </StackPanel>
		  <TextBlock x:Name="SummaryText" DockPanel.Dock="Bottom" Margin="8,4,8,4" Text="{Binding Summary}" />
		  <TextBlock x:Name="ErrorText" DockPanel.Dock="Bottom" Margin="8,4,8,4" Foreground="Firebrick" Text="{Binding Error}" />
		  <DataGrid x:Name="TranslatorGrid" AutoGenerateColumns="False" CanUserAddRows="False" CanUserDeleteRows="False"
		            SelectionUnit="FullRow" HeadersVisibility="Column" GridLinesVisibility="Horizontal" ItemsSource="{Binding Rows}">
		    <DataGrid.Columns>
		      <DataGridTextColumn Header="State" Width="90" IsReadOnly="True" Binding="{Binding State, Mode=OneWay}" />
		      <DataGridTextColumn Width="0.7*" IsReadOnly="True" Binding="{Binding Context, Mode=OneWay}"
		                          Header="{Binding DataContext.ContextHeader, Source={x:Reference ColumnSettings}}"
		                          Visibility="{Binding DataContext.ContextVisibility, Source={x:Reference ColumnSettings}}" />
		      <DataGridTemplateColumn Header="Source" Width="*" IsReadOnly="True">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Source, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="Translation" Width="1.4*">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Translation, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		        <DataGridTemplateColumn.CellEditingTemplate>
		          <DataTemplate><TextBox Text="{Binding Translation, UpdateSourceTrigger=LostFocus}" TextWrapping="Wrap" AcceptsReturn="True" IsReadOnly="{Binding IsReadOnly, Mode=OneWay}" /></DataTemplate>
		        </DataGridTemplateColumn.CellEditingTemplate>
		      </DataGridTemplateColumn>
		      <DataGridCheckBoxColumn Header="Fuzzy" Width="56" Binding="{Binding IsFuzzy}"
		                              Visibility="{Binding DataContext.FuzzyVisibility, Source={x:Reference ColumnSettings}}" />
		      <DataGridTemplateColumn Header="Comment" Width="0.8*">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding TranslatorComment, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		        <DataGridTemplateColumn.CellEditingTemplate>
		          <DataTemplate><TextBox Text="{Binding TranslatorComment, UpdateSourceTrigger=LostFocus}" TextWrapping="Wrap" AcceptsReturn="True" /></DataTemplate>
		        </DataGridTemplateColumn.CellEditingTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="Notes" Width="0.8*" IsReadOnly="True">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Notes, Mode=OneWay}" TextWrapping="Wrap" Foreground="Gray" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		    </DataGrid.Columns>
		  </DataGrid>
		</DockPanel>
		""";
}

/// <summary>
/// The translator's data context: the IDE gives it the file's text, it lists the <see cref="TranslatorModel"/>'s rows, and
/// any edit writes the catalogue's text back (verbatim while nothing was edited), which makes the document dirty.
/// </summary>
public sealed class TranslatorEditorModel : TextDocumentModel
{
	static readonly TranslationFilter[] FilterValues = (TranslationFilter[])Enum.GetValues(typeof(TranslationFilter));

	readonly TranslatorModel model = new TranslatorModel();
	bool writing;
	string error = "";
	int filterIndex;
	string search = "";

	public TranslatorEditorModel()
	{
		model.Changed += (_, _) => {
			writing = true;
			try {
				Text = model.ToText();
			} finally {
				writing = false;
			}
			RaiseNotifyPropertyChangedEvent(nameof(Summary));
		};
		PropertyChanged += (_, e) => {
			if (e.PropertyName == nameof(Text) && !writing)
				Load();
		};
		Saved += (_, _) => model.MarkSaved();
	}

	/// <summary>The rows' model, for the DevFlow actions.</summary>
	public TranslatorModel Model => model;

	public ObservableCollection<TranslatorRow> Rows { get; } = new ObservableCollection<TranslatorRow>();

	public string[] Filters { get; } = Array.ConvertAll(FilterValues, Describe);

	public int FilterIndex {
		get => filterIndex;
		set {
			if (SetProperty(ref filterIndex, Math.Clamp(value, 0, FilterValues.Length - 1))) {
				model.Filter = FilterValues[filterIndex];
				Refresh();
			}
		}
	}

	public string Search {
		get => search;
		set {
			if (SetProperty(ref search, value ?? "")) {
				model.Search = search;
				Refresh();
			}
		}
	}

	public string ContextHeader => model.ContextHeader;

	public string ContextVisibility => model.HasContexts ? "Visible" : "Collapsed";

	public string FuzzyVisibility => model.SupportsFuzzy ? "Visible" : "Collapsed";

	public string Summary {
		get {
			string language = model.Language.Length == 0 ? "" : model.Language + ": ";
			return $"{language}{model.TranslatedCount} of {model.Total} translated ({model.PercentComplete:0}%), {model.FuzzyCount} fuzzy, {model.UntranslatedCount} untranslated"
				+ (model.ObsoleteCount > 0 ? $", {model.ObsoleteCount} obsolete" : "");
		}
	}

	/// <summary>Why the file cannot be translated here; empty when it can.</summary>
	public string Error {
		get => error;
		private set => SetProperty(ref error, value ?? "");
	}

	/// <summary>Shows a filter and a search text, as choosing them in the view does.</summary>
	public void Show(TranslationFilter filter, string searchText)
	{
		Search = searchText ?? "";
		FilterIndex = Array.IndexOf(FilterValues, filter);
		Refresh();
	}

	static string Describe(TranslationFilter value) => value switch {
		TranslationFilter.NeedsWork => "Needs work",
		TranslationFilter.Untranslated => "Untranslated",
		_ => value.ToString()
	};

	// A resource file is translated against its neutral file, read again on every load so a change there shows up.
	void Load()
	{
		if (ResxFormat.CultureOf(FilePath) is not null) {
			string neutral = ResxFormat.NeutralPathOf(FilePath);
			if (!File.Exists(neutral)) {
				Error = "There is no neutral resource file " + Path.GetFileName(neutral) + " to translate against.";
				model.SetFormat(new ResxFormat(""));
			} else {
				Error = "";
				string text;
				try { text = File.ReadAllText(neutral); } catch (IOException) { text = ""; }
				model.SetFormat(new ResxFormat(text));
			}
		} else if (string.Equals(Path.GetExtension(FilePath), ".resx", StringComparison.OrdinalIgnoreCase)) {
			Error = "Only a culture resource file (such as Form1.fr.resx) can be translated.";
			model.SetFormat(new ResxFormat(""));
		} else {
			Error = "";
			model.SetFormat(new PoFormat());
		}
		model.Load(Text);
		Refresh();
	}

	void Refresh()
	{
		Rows.Clear();
		foreach (TranslatorRow row in model.VisibleRows)
			Rows.Add(row);
		foreach (string name in new[] { nameof(ContextHeader), nameof(ContextVisibility), nameof(FuzzyVisibility), nameof(Summary) })
			RaiseNotifyPropertyChangedEvent(name);
	}
}
