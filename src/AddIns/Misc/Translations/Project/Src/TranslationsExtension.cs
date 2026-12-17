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
/// translated against its neutral file (<c>Form1.resx</c>): a filter and search box, one row per entry and the progress line.
/// </summary>
[Contribution]
public sealed class TranslatorEditor : DocumentEditor
{
	public override DocumentEditorConfiguration DocumentEditorConfiguration => new("${res:Translator.Title}", ".po", ".resx") {
		Secondary = true,
		// Only culture resource files have a neutral file to translate against; the model checks the culture itself.
		FileNamePattern = @"(?i)(\.po|\.[a-z]{2,3}(-[a-z0-9]+)*\.resx)$",
	};

	public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		=> Task.FromResult<RemoteUserControl>(new TranslatorControl(new TranslatorEditorModel(), Localize(Xaml)));

	sealed class TranslatorControl(TranslatorEditorModel model, string xaml) : RemoteUserControl(model, xaml)
	{
		protected override void Dispose(bool disposing)
		{
			if (disposing) model.Dispose();
			base.Dispose(disposing);
		}
	}

	/// <summary>The markup with its <c>${res:...}</c> texts in the language of the IDE.</summary>
	static string Localize(string xaml)
		=> Regex.Replace(xaml, @"\$\{res:[^}]+\}", match => SecurityElement.Escape(StringParser.Parse(match.Value)));

	// The proxy carries the data context to the columns, which are not in the visual tree.
	internal const string Xaml = """
		<DockPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		           xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
		  <FrameworkElement x:Name="ColumnSettings" DockPanel.Dock="Top" Visibility="Collapsed" />
		  <!-- Wrapping: between two tool windows there is room for half of it. -->
		  <WrapPanel DockPanel.Dock="Top" Margin="8,6,8,2">
		    <ComboBox x:Name="FilterBox" MinWidth="140" Margin="0,0,8,4" ItemsSource="{Binding Filters}" SelectedIndex="{Binding FilterIndex}" />
		    <StackPanel Orientation="Horizontal" Margin="0,0,12,4">
		      <TextBlock Text="${res:AddInManager2.AddInsView.Search}" VerticalAlignment="Center" Margin="0,0,6,0" />
		      <TextBox x:Name="SearchBox" Width="200" Text="{Binding Search, UpdateSourceTrigger=PropertyChanged}" />
		    </StackPanel>
		    <Button x:Name="ConfirmListedButton" Content="${res:Translator.ConfirmListed}" Margin="0,0,6,4" Padding="8,1,8,1"
		            Command="{Binding ConfirmListed}" Visibility="{Binding ReviewVisibility}" />
		    <Button x:Name="GlossaryButton" Content="${res:Translator.Glossary}" Margin="0,0,6,4" Padding="8,1,8,1"
		            Command="{Binding OpenGlossary}" Visibility="{Binding GlossaryVisibility}" />
		    <ToggleButton x:Name="ReplaceButton" Content="${res:Translator.Replace}" Margin="0,0,6,4" Padding="8,1,8,1" IsChecked="{Binding IsReplacing}" />
		    <ToggleButton x:Name="LanguagesButton" Content="${res:Translator.Languages}" Margin="0,0,12,4" Padding="8,1,8,1" IsChecked="{Binding ShowsLanguages}" />
		    <StackPanel Orientation="Horizontal" Margin="0,0,0,4">
		      <TextBlock Text="${res:Translator.Reference}" VerticalAlignment="Center" Margin="0,0,6,0" />
		      <ComboBox x:Name="ReferenceBox" MinWidth="100" ItemsSource="{Binding ReferenceNames}" SelectedIndex="{Binding ReferenceIndex}" />
		    </StackPanel>
		  </WrapPanel>
		  <WrapPanel x:Name="ReplacePanel" DockPanel.Dock="Top" Margin="8,0,8,2" Visibility="{Binding ReplaceVisibility}">
		    <StackPanel Orientation="Horizontal" Margin="0,0,12,4">
		      <TextBlock Text="${res:Translator.Replace.Find}" VerticalAlignment="Center" Margin="0,0,6,0" />
		      <TextBox x:Name="FindBox" Width="160" Text="{Binding Find, UpdateSourceTrigger=PropertyChanged}" />
		    </StackPanel>
		    <StackPanel Orientation="Horizontal" Margin="0,0,12,4">
		      <TextBlock Text="${res:Translator.Replace.With}" VerticalAlignment="Center" Margin="0,0,6,0" />
		      <TextBox x:Name="ReplaceWithBox" Width="160" Text="{Binding ReplaceWith, UpdateSourceTrigger=PropertyChanged}" />
		    </StackPanel>
		    <CheckBox x:Name="MatchCaseBox" Content="${res:Translator.Replace.MatchCase}" VerticalAlignment="Center" Margin="0,0,12,4" IsChecked="{Binding MatchCase}" />
		    <Button x:Name="PreviewButton" Content="${res:Translator.Replace.Preview}" Margin="0,0,6,4" Padding="8,1,8,1" Command="{Binding PreviewReplace}" />
		    <Button x:Name="ApplyButton" Content="${res:Translator.Replace.Apply}" Margin="0,0,12,4" Padding="8,1,8,1"
		            Command="{Binding ApplyReplace}" IsEnabled="{Binding CanApplyReplace}" />
		    <TextBlock x:Name="ReplaceText" Text="{Binding ReplaceMessage}" VerticalAlignment="Center" Margin="0,0,0,4" />
		  </WrapPanel>
		  <TextBlock x:Name="SummaryText" DockPanel.Dock="Bottom" Margin="8,4,8,4" Text="{Binding Summary}" />
		  <TextBlock x:Name="ErrorText" DockPanel.Dock="Bottom" Margin="8,4,8,4" Foreground="Firebrick" TextWrapping="Wrap" Text="{Binding Error}" Visibility="{Binding ErrorVisibility}" />
		  <Grid>
		  <DataGrid x:Name="LanguagesGrid" AutoGenerateColumns="False" CanUserAddRows="False" CanUserDeleteRows="False" IsReadOnly="True"
		            SelectionUnit="FullRow" HeadersVisibility="Column" GridLinesVisibility="Horizontal" ItemsSource="{Binding Languages}" Visibility="{Binding LanguagesVisibility}">
		    <DataGrid.Columns>
		      <DataGridTextColumn Header="${res:Translator.Language}" Width="*" MinWidth="170" Binding="{Binding Progress.DisplayName, Mode=OneWay}" />
		      <DataGridTemplateColumn Width="90" MinWidth="90">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><Button Content="${res:Translator.Open}" Command="{Binding Open}" Margin="4,2,4,2" Padding="8,1,8,1" /></DataTemplate>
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
		            SelectionUnit="FullRow" HeadersVisibility="Column" GridLinesVisibility="Horizontal" ItemsSource="{Binding Rows}">
		    <DataGrid.Columns>
		      <DataGridTemplateColumn Header="${res:MainWindow.Windows.Debug.Processes.State}" Width="90" MinWidth="90" IsReadOnly="True" SortMemberPath="StateText">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding StateText, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Width="0.7*" MinWidth="120" IsReadOnly="True" SortMemberPath="Context"
		                          Header="{Binding DataContext.ContextHeader, Source={x:Reference ColumnSettings}}"
		                          Visibility="{Binding DataContext.ContextVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Context, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:Translator.Source}" Width="*" MinWidth="160" IsReadOnly="True">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Source, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Width="*" MinWidth="160" IsReadOnly="True" Header="{Binding DataContext.ReferenceHeader, Source={x:Reference ColumnSettings}}"
		                              Visibility="{Binding DataContext.ReferenceVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Reference, Mode=OneWay}" TextWrapping="Wrap" Foreground="Gray" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:Translator.Translation}" Width="1.4*" MinWidth="180">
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
		      <DataGridTemplateColumn Header="${res:Translator.Replace.Result}" Width="1.4*" MinWidth="180" IsReadOnly="True"
		                              Visibility="{Binding DataContext.PreviewVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate>
		            <StackPanel Margin="4,2,4,2">
		              <TextBlock Text="{Binding Replacement, Mode=OneWay}" TextWrapping="Wrap" />
		              <TextBlock Text="{Binding ReplacementProblems, Mode=OneWay}" TextWrapping="Wrap" Foreground="Firebrick" />
		            </StackPanel>
		          </DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:Translator.Problems}" Width="0.8*" MinWidth="100" IsReadOnly="True"
		                              Visibility="{Binding DataContext.ProblemsVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding ProblemText, Mode=OneWay}" TextWrapping="Wrap" Foreground="Firebrick" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridCheckBoxColumn Header="${res:Translator.Fuzzy}" Width="56" MinWidth="56" Binding="{Binding IsFuzzy}"
		                              Visibility="{Binding DataContext.FuzzyVisibility, Source={x:Reference ColumnSettings}}" />
		      <DataGridTemplateColumn Header="${res:Translator.Accept}" Width="64" MinWidth="64"
		                              Visibility="{Binding DataContext.ReviewVisibility, Source={x:Reference ColumnSettings}}">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><CheckBox IsChecked="{Binding IsAccepted, UpdateSourceTrigger=PropertyChanged}" IsEnabled="{Binding CanAccept, Mode=OneWay}" HorizontalAlignment="Center" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:ResourceEditor.ResourceEdit.CommentColumn}" Width="0.8*" MinWidth="100">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding TranslatorComment, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		        <DataGridTemplateColumn.CellEditingTemplate>
		          <DataTemplate><TextBox Text="{Binding TranslatorComment, UpdateSourceTrigger=LostFocus}" TextWrapping="Wrap" AcceptsReturn="True" /></DataTemplate>
		        </DataGridTemplateColumn.CellEditingTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTemplateColumn Header="${res:Translator.Notes}" Width="0.8*" MinWidth="100" IsReadOnly="True">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><TextBlock Text="{Binding Notes, Mode=OneWay}" TextWrapping="Wrap" Foreground="Gray" Margin="4,2,4,2" /></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		    </DataGrid.Columns>
		  </DataGrid>
		  </Grid>
		</DockPanel>
		""";
}

/// <summary>A line of the list of all languages.</summary>
public sealed class LanguageRow
{
	public LanguageRow(LanguageProgress progress)
	{
		Progress = progress;
		Open = new AsyncCommand((_, _) => {
			TranslatorEditorModel.ShowTranslator(progress.Path);
			return Task.CompletedTask;
		});
	}

	public LanguageProgress Progress { get; }

	public AsyncCommand Open { get; }
}

/// <summary>
/// The translator's data context: the IDE gives it the file's text, it lists the <see cref="TranslatorModel"/>'s rows, and
/// any edit writes the catalogue's text back (verbatim while nothing was edited), which makes the document dirty.
/// </summary>
public sealed class TranslatorEditorModel : TextDocumentModel, IDisposable
{
	static readonly TranslationFilter[] FilterValues = (TranslationFilter[])Enum.GetValues(typeof(TranslationFilter));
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
			writing = true;
			try {
				Text = model.ToText();
			} finally {
				writing = false;
			}
			NotifyReplace(); // typing ends a preview
			RaiseNotifyPropertyChangedEvent(nameof(Summary));
			RaiseNotifyPropertyChangedEvent(nameof(ProblemsVisibility));
		};
		model.Reviewed += (_, _) => {
			// The document does not change, so nothing would save them. With unsaved edits they wait for the save.
			if (!model.IsDirty) SaveReviews();
			RaiseNotifyPropertyChangedEvent(nameof(Summary));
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
		PropertyChanged += (_, e) => {
			if (e.PropertyName == nameof(Text) && !writing)
				Load();
		};
		Saved += (_, _) => {
			model.MarkSaved();
			SaveReviews();
		};
	}

	public void Dispose() => FileUtility.FileSaved -= OnFileSaved;

	// The glossary is edited in a tab of its own; what it says counts as soon as it is saved.
	void OnFileSaved(object? sender, FileNameEventArgs e)
	{
		if (!model.ComparesEntries || GlossaryPath.Length == 0 || !FileUtility.IsEqualFileName(e.FileName, GlossaryPath))
			return;
		SD.MainThread.InvokeIfRequired(() => {
			Error = "";
			model.CancelReplacements();
			LoadGlossary();
			Refresh();
		});
	}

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

	public string ReferenceVisibility => model.HasReference ? "Visible" : "Collapsed";

	void LoadReferences()
	{
		try {
			referenceFiles = TranslationLanguages.FilesOf(FilePath).Where(f => !FileUtility.IsEqualFileName(f, FilePath)).ToArray();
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
			if (index > 0) other = TranslationLanguages.Open(referenceFiles[index - 1]);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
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
		string own = FilePath;
		var ownProgress = LanguageProgress.Of(own, model);
		List<LanguageProgress> progress;
		try {
			progress = await Task.Run(() => TranslationLanguages.FilesOf(own).AsParallel().AsOrdered()
				.Select(f => FileUtility.IsEqualFileName(f, own) ? ownProgress : TranslationLanguages.Read(f)).ToList());
		} catch (Exception ex) {
			SD.MainThread.InvokeIfRequired(() => Error = ex.GetBaseException().Message);
			return;
		}
		SD.MainThread.InvokeIfRequired(() => {
			Languages.Clear();
			if (!showsLanguages) return;
			foreach (var language in progress) Languages.Add(new LanguageRow(language));
		});
	}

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

	public string PreviewVisibility => model.Replacements is { Count: > 0 } ? "Visible" : "Collapsed";

	/// <summary>How many of the previewed replacements are selected.</summary>
	public string ReplaceMessage => model.Replacements switch {
		null => "",
		{ Count: 0 } => StringParser.Parse("${res:Translator.Replace.NoMatch}"),
		var found => model.SelectedReplacementCount + " / " + found.Count
	};

	/// <summary>Lists the replacements in the translations listed now, for <see cref="Apply"/>.</summary>
	internal void Preview()
	{
		model.PreviewReplacements(Find, ReplaceWith, MatchCase);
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

	void NotifyReplace()
	{
		foreach (string name in new[] { nameof(PreviewVisibility), nameof(CanApplyReplace), nameof(ReplaceMessage) })
			RaiseNotifyPropertyChangedEvent(name);
	}

	string GlossaryPath => FilePath.Length == 0 ? "" : FilePath + TranslationGlossary.FileExtension;

	/// <summary>Opens the glossary of the file, which is created the first time.</summary>
	public AsyncCommand OpenGlossary { get; }

	public string GlossaryVisibility => model.ComparesEntries && GlossaryPath.Length > 0 ? "Visible" : "Collapsed";

	internal void OpenGlossaryFile()
	{
		try {
			if (!File.Exists(GlossaryPath)) File.WriteAllText(GlossaryPath, TranslationGlossary.Template);
			SD.FileService.OpenFile(FileName.Create(GlossaryPath));
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			Error = ex.Message;
		}
	}

	void LoadGlossary()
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

	public string[] Filters { get; } = [.. Array.ConvertAll(FilterValues, Describe),
		.. Array.ConvertAll(KindValues, kind => Describe(TranslationFilter.Problems) + ": " + Describe(new TranslationProblem(kind)))];

	/// <summary>Confirms every listed translation (<see cref="TranslatorModel.ConfirmListed"/>).</summary>
	public AsyncCommand ConfirmListed { get; }

	public int FilterIndex {
		get => filterIndex;
		set {
			if (SetProperty(ref filterIndex, Math.Clamp(value, 0, Filters.Length - 1))) {
				int kind = filterIndex - FilterValues.Length;
				model.Filter = kind < 0 ? FilterValues[filterIndex] : TranslationFilter.Problems;
				model.ProblemKind = kind < 0 ? null : KindValues[kind];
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

	public string ContextVisibility => model.HasContexts ? "Visible" : "Collapsed";

	public string FuzzyVisibility => model.SupportsFuzzy ? "Visible" : "Collapsed";

	public string ReviewVisibility => model.Reviews != null ? "Visible" : "Collapsed";

	public string Summary {
		get {
			var parts = new List<string>();
			if (model.Language.Length > 0) parts.Add(model.Language);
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
		private set {
			if (SetProperty(ref error, value ?? ""))
				RaiseNotifyPropertyChangedEvent(nameof(ErrorVisibility));
		}
	}

	public string ErrorVisibility => error.Length > 0 ? "Visible" : "Collapsed";

	/// <summary>Shows a filter and a search text, as choosing them in the view does.</summary>
	public void Show(TranslationFilter filter, string searchText, TranslationProblemKind? kind = null)
	{
		Search = searchText ?? "";
		FilterIndex = kind is { } value ? FilterValues.Length + Array.IndexOf(KindValues, value) : Array.IndexOf(FilterValues, filter);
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
		if (ResxFormat.CultureOf(FilePath) is { } culture) {
			string neutral = ResxFormat.NeutralPathOf(FilePath);
			if (!File.Exists(neutral)) {
				Error = StringParser.Format("${res:Translator.NoNeutralFile}", Path.GetFileName(neutral));
				model.SetFormat(new ResxFormat(""));
			} else {
				Error = "";
				string text;
				try { text = File.ReadAllText(neutral); } catch (IOException) { text = ""; }
				model.SetFormat(new ResxFormat(text, culture, LoadReviews()));
			}
		} else if (string.Equals(Path.GetExtension(FilePath), ".resx", StringComparison.OrdinalIgnoreCase)) {
			Error = StringParser.Parse("${res:Translator.NotACultureFile}");
			model.SetFormat(new ResxFormat(""));
		} else {
			Error = "";
			model.SetFormat(new PoFormat());
		}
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

	void Refresh()
	{
		Rows.Clear();
		foreach (TranslatorRow row in model.Replacements is { Count: > 0 } found ? found : model.VisibleRows)
			Rows.Add(row);
		NotifyReplace();
		foreach (string name in new[] { nameof(ContextHeader), nameof(ContextVisibility), nameof(FuzzyVisibility), nameof(ProblemsVisibility), nameof(ReviewVisibility), nameof(GlossaryVisibility), nameof(Summary) })
			RaiseNotifyPropertyChangedEvent(name);
	}
}
