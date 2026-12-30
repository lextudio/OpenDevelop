using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;
using Microsoft.Win32;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.Translations;

/// <summary>
/// One language of a translation project: the entries of all its files as one list, with the project's terms beside it. Each
/// culture file and the termbase is a file of the view, so that the IDE saves the changed ones, reloads what changes on disk and
/// shares them with other views (the termbase with every other language). A culture file that is missing becomes one with its
/// first translation. In a project of the translation SDK the build writes the culture files, and the view has the XLIFF file only.
/// </summary>
public sealed class TranslationProjectView : AbstractViewContent
{
	/// <summary>A file of the view, with its text as it was last loaded or saved.</summary>
	sealed class Part
	{
		public required string Path { get; init; }
		/// <summary>The neutral file; null for the termbase.</summary>
		public TranslationSource? Source { get; init; }
		public OpenedFile? Opened { get; set; }
		public string Text { get; set; } = "";
		public Encoding Encoding { get; set; } = new UTF8Encoding(false);
		/// <summary>What the list shows of it; null when it cannot be read.</summary>
		public TranslationFile? File { get; set; }
		/// <summary>Whether <see cref="Text"/> is newer than <see cref="File"/>.</summary>
		public bool IsLoaded { get; set; }
	}

	readonly List<Part> parts;
	readonly Part terms;
	/// <summary>The XLIFF file of the language; null when the project keeps none.</summary>
	readonly Part? interchange;
	XliffFile? xliff;
	readonly ProjectTranslatorModel model;
	Termbase? termbase;
	FrameworkElement? root;
	bool adding, rebuildQueued, termsChanged;

	// ToolTipOpening goes to the element of the tip only and does not bubble, so the view cannot listen to it for its labels.
	static TranslationProjectView() => EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Border),
		System.Windows.Controls.ToolTipService.ToolTipOpeningEvent, new System.Windows.Controls.ToolTipEventHandler(ShowWorkflow));

	public TranslationProjectView(TranslationWorkspace workspace, string language)
	{
		Workspace = workspace;
		Language = language;
		TitleName = workspace.Name + " (" + language + ")";
		InfoTip = workspace.ProjectFile + " (" + LanguageProgress.NameOf(language) + ")";
		terms = new Part { Path = workspace.TermbasePath };
		parts = workspace.Sources.Select(s => new Part { Path = s.FileFor(language), Source = s }).Append(terms).ToList();
		if (workspace.XliffPathFor(language) is { } xliffPath) parts.Add(interchange = new Part { Path = xliffPath });
		model = new ProjectTranslatorModel(this);
		foreach (var part in parts)
			if (!IsBuilt(part) && (File.Exists(part.Path) || SD.FileService.GetOpenedFile(FileName.Create(part.Path)) != null)) Open(part);
		QueueRebuild();
	}

	public TranslationWorkspace Workspace { get; }
	public string Language { get; }
	public ProjectTranslatorModel Model => model;
	internal Termbase? Termbase => termbase;

	public override object Control => Root;

	internal FrameworkElement Root {
		get {
			if (root == null) {
				root = (FrameworkElement)XamlReader.Parse(TranslatorEditor.Localize(ProjectTranslatorModel.Xaml));
				root.DataContext = model;
				var grid = (System.Windows.Controls.DataGrid)root.FindName("TranslatorGrid");
				CellTextEditing.Attach(grid);
				grid.Sorting += (_, e) => SortByWorkflow(grid, e);
				var diagram = new RelatedDiagram(new RelatedDiagramTexts {
					Name = (relation, term) => StringParser.Format("${res:Translator.Related." + relation + "}", term),
					Why = (relation, common) => StringParser.Format("${res:Translator.Related.Why." + relation + "}", common),
					Term = model.TranslationOfTerm,
					Other = StringParser.Parse("${res:Translator.Related.Other}"),
					Differs = StringParser.Parse("${res:Translator.Related.Differs}"),
					Hint = StringParser.Parse("${res:Translator.Related.Hint}"),
					Use = StringParser.Parse("${res:Translator.Related.Use}"),
					UseIcon = PresentationResourceService.GetBitmapSource("Icons.16x16.PasteReplace"),
				}) { Go = model.GoTo, Use = model.Use, ShowAll = () => model.ShowsDiagram = false };
				((System.Windows.Controls.ContentControl)root.FindName("DiagramHost")).Content = diagram;
				model.RelatedListed += (_, _) => diagram.Show(model.SelectedRow, model.Related.Select(r => r.Entry));
				var menu = new MenuPreview(StringParser.Parse("${res:Translator.Menu}"), StringParser.Parse("${res:Translator.Menu.SameKey}")) { Margin = new Thickness(4, 0, 8, 6), Go = model.GoTo };
				((System.Windows.Controls.ContentControl)root.FindName("MenuHost")).Content = menu;
				model.PlacesListed += (_, _) => menu.Show(model.MenuOfEntry, model.SelectedRow, model.RowOf);
				// Another entry can be chosen from outside the list.
				grid.SelectionChanged += (_, _) => { if (grid.SelectedItem is { } row) grid.ScrollIntoView(row); };
				ConnectEditor(root, grid);
			}
			return root;
		}
	}

	// The tip is made when it is wanted: the list has thousands of entries.
	static void ShowWorkflow(object sender, System.Windows.Controls.ToolTipEventArgs e)
	{
		if (e.OriginalSource is not FrameworkElement { Name: "WorkflowLabel", DataContext: TranslatorRow row } label) return;
		if (WorkflowTip.For(row) is { } tip) label.ToolTip = tip; else e.Handled = true;
	}

	// What is left to do first: the state, and in it the review.
	static void SortByWorkflow(System.Windows.Controls.DataGrid grid, System.Windows.Controls.DataGridSortingEventArgs e)
	{
		if (e.Column.SortMemberPath != nameof(TranslatorRow.State)) return;
		e.Handled = true;
		var direction = e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
		foreach (var column in grid.Columns) column.SortDirection = null;
		using (grid.Items.DeferRefresh()) {
			grid.Items.SortDescriptions.Clear();
			grid.Items.SortDescriptions.Add(new SortDescription(nameof(TranslatorRow.State), direction));
			grid.Items.SortDescriptions.Add(new SortDescription(nameof(TranslatorRow.Level), direction));
		}
		e.Column.SortDirection = direction;
	}

	/// <summary>The text box of the selected entry, and the keys that go on to the next one.</summary>
	void ConnectEditor(FrameworkElement root, System.Windows.Controls.DataGrid grid)
	{
		var box = (System.Windows.Controls.TextBox)root.FindName("TranslationBox");
		// What is typed is written a moment later, or when the box loses the focus. Neither may be too late.
		model.CommitBox = () => box.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
		model.CommitCell = () => grid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
		model.WriteCell = () => CellTextEditing.Write(grid);
		var terms = (FrameworkElement)root.FindName("TermsPanel");
		// In a small window the terms give way before the list.
		((FrameworkElement)terms.Parent).SizeChanged += (_, e) => terms.Width = Math.Clamp(e.NewSize.Width - 600, 200, 330);
		root.PreviewKeyDown += (_, e) => {
			var modifiers = Keyboard.Modifiers;
			if (e.Key != Key.Enter || modifiers != ModifierKeys.Control && modifiers != (ModifierKeys.Control | ModifierKeys.Shift) || terms.IsKeyboardFocusWithin) return;
			e.Handled = true;
			var inBox = box.IsKeyboardFocusWithin;
			var inGrid = grid.IsKeyboardFocusWithin;
			if (modifiers == ModifierKeys.Control) model.MarkAndGoOn(); else model.GoOn();
			if (inBox) box.CaretIndex = box.Text.Length;
			else if (inGrid && grid.SelectedItem is { } row) {
				grid.Focus();
				grid.CurrentCell = new(row, grid.CurrentColumn ?? grid.Columns[0]);
			}
		};
	}

	// None of the files is "the" file: with one of them the tab would be opened again as that file's editor.
	public override OpenedFile? PrimaryFile => null;
	public override FileName? PrimaryFileName => null;
	public override bool IsViewOnly => false;
	public override bool CloseWithSolution => true;

	/// <summary>Whether the build writes the file: its translations are in the XLIFF file only, and it is no file of the view.</summary>
	bool IsBuilt(Part part) => part.Source != null && Workspace.BuildsCultureFiles;

	void Open(Part part)
	{
		part.Opened = SD.FileService.GetOrCreateOpenedFile(FileName.Create(part.Path));
		part.Opened.IsDirtyChanged += OnFileIsDirtyChanged;
		Files.Add(part.Opened);
	}

	Part PartOf(OpenedFile file) => parts.First(p => p.Opened == file);

	public override void Load(OpenedFile file, Stream stream)
	{
		if (adding) return;
		var part = PartOf(file);
		using (var reader = new StreamReader(stream, part.Encoding, true, 4096, true)) {
			part.Text = reader.ReadToEnd();
			part.Encoding = reader.CurrentEncoding;
		}
		part.IsLoaded = true;
		if (part == terms) termbase = null;
		if (part == interchange) {
			xliff = null;
			// What the other files have is compared with it again, except where there are edits.
			foreach (var other in parts) other.IsLoaded |= other.File is { IsDirty: false };
		}
		// Every file is loaded on its own; the list is made once.
		QueueRebuild();
	}

	public override void Save(OpenedFile file, Stream stream)
	{
		model.WriteEdits();
		var part = PartOf(file);
		if (part == terms) {
			if (termsChanged && termbase != null) part.Text = termbase.ToText();
			termsChanged = false;
		} else if (part == interchange) {
			if (xliff != null) {
				var glossary = termbase?.GlossaryFor(Language);
				foreach (var other in parts) {
					if (other.File == null) continue;
					if (IsBuilt(other)) other.File.MarkSaved();
					xliff.Take(other.File, Workspace.OriginalOf(other.Source!), glossary);
					other.File.Reviews?.MarkSaved();
				}
				part.Text = xliff.ToText();
				xliff.MarkSaved();
			}
		} else if (part.File != null) {
			part.Text = part.File.ToText();
			part.File.MarkSaved();
		}
		stream.Write(part.Encoding.GetPreamble());
		stream.Write(part.Encoding.GetBytes(part.Text));
	}

	void QueueRebuild()
	{
		if (rebuildQueued) return;
		rebuildQueued = true;
		Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Rebuild));
	}

	/// <summary>Lists what the files say now. Only a file that was loaded again is read again: the others keep their unsaved edits.</summary>
	internal void Rebuild()
	{
		if (!rebuildQueued || IsDisposed) return;
		rebuildQueued = false;
		var errors = new List<string>();
		if (interchange != null && xliff == null) {
			try {
				xliff = Workspace.OpenXliff(Language, interchange.Text);
				// The files with unsaved edits are not read again.
				foreach (var part in parts.Where(p => p.File != null && !p.IsLoaded)) xliff!.TakeNewer(part.File!, Workspace.OriginalOf(part.Source!));
			} catch (FormatException ex) {
				Report(interchange, ex);
			}
		}
		if (xliff != null) errors.AddRange(Workspace.WarningsFor(xliff).Select(w => StringParser.Format("${res:Translator.Project.FileNotRead}", w.Name, w.Message)));
		foreach (var part in parts.Where(p => p.Source != null)) {
			if (part.File != null && !part.IsLoaded) continue;
			part.IsLoaded = false;
			// Decisions that wait for a save outlive a reload.
			var reviews = interchange == null && part.File?.Reviews is { IsDirty: true } waiting ? waiting : null;
			if (xliff != null && part.File is { IsDirty: false, Reviews.IsDirty: true }) xliff.Take(part.File, Workspace.OriginalOf(part.Source!), null);
			part.File = null;
			// A broken XLIFF file was reported. Shown without its translations, the texts would be saved without them.
			if (xliff == null && IsBuilt(part)) continue;
			try {
				part.File = xliff == null ? TranslationWorkspace.OpenFile(part.Source!, Language, part.Text, reviews) : Workspace.OpenFile(part.Source!, Language, xliff, text: part.Text);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) {
				Report(part, ex);
			}
		}
		if (termbase == null) {
			IReadOnlyList<ReferencedTermbase> references = [];
			try {
				references = Workspace.OpenReferences();
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) {
				// The terms of the project itself are still used.
				errors.Add(StringParser.Format("${res:Translator.Project.FileNotRead}", string.Join(", ", Workspace.References.Select(r => r.Name)), ex.Message));
			}
			try {
				termbase = new Termbase(terms.Text, Workspace.SourceLanguage) { References = references };
				termsChanged = false;
			} catch (FormatException ex) {
				Report(terms, ex);
			}
		}
		model.Show(parts.Select(p => p.File).OfType<TranslationFile>().ToList(), string.Join("\n", errors));
		// What was translated in the XLIFF file has to be saved in the file of the program.
		foreach (var part in parts) {
			if (part.File is not { IsDirty: true }) continue;
			if (!IsBuilt(part) && part.Opened is not { IsDirty: true }) MakeDirty(part);
			// The XLIFF file on the disk still says who made and checked the old text. Read again, it counts as saved.
			if (xliff != null && interchange!.Opened is not { IsDirty: true }) MakeDirty(interchange);
		}

		void Report(Part part, Exception ex) => errors.Add(StringParser.Format("${res:Translator.Project.FileNotRead}", Path.GetRelativePath(Path.GetDirectoryName(Workspace.ProjectFile)!, part.Path), ex.Message));
	}

	internal void OnTranslationsEdited()
	{
		foreach (var part in parts)
			if (part.File is { IsDirty: true } && !IsBuilt(part)) MakeDirty(part);
		if (xliff != null) MakeDirty(interchange!);
	}

	internal void OnTermsEdited()
	{
		termsChanged = true;
		MakeDirty(terms);
	}

	void MakeDirty(Part part)
	{
		if (part.Opened == null) {
			adding = true;
			try {
				// The folder of a language is new with its first file.
				Directory.CreateDirectory(Path.GetDirectoryName(part.Path)!);
				SD.FileService.GetOrCreateOpenedFile(FileName.Create(part.Path)).SetData([]);
				Open(part);
				part.Opened!.SwitchedToView(this);
			} finally {
				adding = false;
			}
		}
		part.Opened.MakeDirty();
	}

	void OnFileIsDirtyChanged(object? sender, EventArgs e)
	{
		if (sender is OpenedFile { IsDirty: false }) SaveSettledReviews();
	}

	/// <summary>Saves the review state of the files that have no unsaved edits.</summary>
	internal void SaveSettledReviews()
	{
		if (interchange != null) {
			// The XLIFF file has them, and is saved like the others.
			if (xliff != null && parts.Any(p => p.File?.Reviews is { IsDirty: true })) MakeDirty(interchange);
			return;
		}
		foreach (var part in parts) {
			if (part.File is not { IsDirty: false, Reviews: { IsDirty: true } reviews }) continue;
			var path = part.Path + TranslationReviews.FileExtension;
			try {
				File.WriteAllText(path, reviews.ToText());
				reviews.MarkSaved();
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				model.ShowError(StringParser.Format("${res:Translator.ReviewNotSaved}", Path.GetFileName(path), ex.Message));
			}
		}
	}

	public override void Dispose()
	{
		foreach (var part in parts)
			if (part.Opened != null) part.Opened.IsDirtyChanged -= OnFileIsDirtyChanged;
		model.ForgetAccount();
		model.Dispose();
		base.Dispose();
	}
}

/// <summary>A term of the project in the view's language. Several words of a kind are separated with "|".</summary>
public sealed class TermRow : NotifyPropertyChangedObject
{
	readonly ProjectTranslatorModel owner;

	internal TermRow(ProjectTranslatorModel owner, TermConcept concept, string origin = "")
	{
		this.owner = owner;
		Concept = concept;
		Origin = origin;
	}

	/// <summary>The project that has the term, when it is not this one.</summary>
	internal string Origin { get; }
	/// <summary>Whether the term is another project's, and can only be read.</summary>
	public bool IsReadOnly => Origin.Length > 0;
	public bool CanEdit => !IsReadOnly;
	public string OriginText => IsReadOnly ? StringParser.Format("${res:Translator.Terms.From}", Origin) : "";
	public string OriginVisibility => IsReadOnly ? "Visible" : "Collapsed";

	internal TermConcept Concept { get; private set; }
	internal int Count, WrongCount;

	/// <summary>The words of the source language.</summary>
	public string Source { get => Join(owner.SourceTerms(Concept).Where(t => t.Status != TermStatus.Deprecated)); set => owner.ChangeSource(this, Words(value)); }
	public string Preferred { get => Join(TermStatus.Preferred); set => Change(TermStatus.Preferred, value); }
	public string Admitted { get => Join(TermStatus.Admitted); set => Change(TermStatus.Admitted, value); }
	public string Forms { get => Join(TermStatus.Form); set => Change(TermStatus.Form, value); }
	public string Avoided { get => Join(TermStatus.Deprecated); set => Change(TermStatus.Deprecated, value); }
	public string Definition { get => Concept.Definition; set { if ((value ?? "").Trim() != Concept.Definition) owner.ChangeDefinition(this, value ?? ""); } }
	/// <summary>How many entries have the term in their source.</summary>
	public string Uses => Count.ToString();
	/// <summary>In how many of them the translation does not follow it.</summary>
	public string Wrong => WrongCount == 0 ? "" : WrongCount.ToString();

	string Join(TermStatus status) => Join(owner.TranslatedTerms(Concept).Where(t => t.Status == status));
	static string Join(IEnumerable<Term> terms) => string.Join(" | ", terms.Select(t => t.Text));
	internal static string[] Words(string? value) => (value ?? "").Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();

	void Change(TermStatus status, string? value)
	{
		var words = Words(value);
		if (words.SequenceEqual(owner.TranslatedTerms(Concept).Where(t => t.Status == status).Select(t => t.Text))) return;
		// A word has one status: the one it was given last.
		owner.ChangeTerms(this, owner.TranslatedTerms(Concept).Where(t => t.Status != status && !words.Contains(t.Text)).Concat(words.Select(w => new Term(w, status)))
			.OrderBy(t => t.Status).ToList());
	}

	internal void Update(TermConcept concept, int count, int wrongCount)
	{
		(Concept, Count, WrongCount) = (concept, count, wrongCount);
		foreach (var name in new[] { nameof(Source), nameof(Preferred), nameof(Admitted), nameof(Forms), nameof(Avoided), nameof(Definition), nameof(Uses), nameof(Wrong) })
			RaiseNotifyPropertyChangedEvent(name);
	}
}

/// <summary>A line of the related entries.</summary>
public sealed class RelatedRow
{
	internal RelatedRow(RelatedEntry entry, Action<TranslatorRow> goTo, Action<TranslatorRow> use)
	{
		Entry = entry;
		Use = new AsyncCommand((_, _) => {
			use(entry.Row);
			return Task.CompletedTask;
		});
		Go = new AsyncCommand((_, _) => {
			goTo(entry.Row);
			return Task.CompletedTask;
		});
	}

	internal RelatedEntry Entry { get; }
	/// <summary>The entry itself, so that what is changed in it shows here at once.</summary>
	public TranslatorRow Row => Entry.Row;
	public string Kind => Entry.Relation.ToString();
	public string Relation => StringParser.Format("${res:Translator.Related." + Entry.Relation + "}", Entry.Term);
	public AsyncCommand Go { get; }
	/// <summary>Takes its translation over.</summary>
	public AsyncCommand Use { get; }
}

/// <summary>A place where the program shows the selected entry.</summary>
public sealed class PlaceRow
{
	internal PlaceRow(TextPlace place, IReadOnlyDictionary<string, string> texts)
	{
		var parts = place.Parts.Select(p => Regex.Replace(p, @"\$\{res:([^}]+)\}", m => texts.TryGetValue(m.Groups[1].Value, out var text) ? text : m.Groups[1].Value)).Select(RelatedEntries.WithoutAccessKey);
		Source = Path.GetFileName(place.Path) + ":" + place.Line;
		Text = place.Parts.Count == 0 ? Source : string.Join(" \u203A ", parts);
		Open = new AsyncCommand((_, _) => {
			SD.FileService.JumpToFilePosition(FileName.Create(place.Path), place.Line, 1);
			return Task.CompletedTask;
		});
	}

	public string Text { get; }
	/// <summary>The source file and the line.</summary>
	public string Source { get; }
	public AsyncCommand Open { get; }
}

/// <summary>The data context of <see cref="TranslationProjectView"/>: the translator's, with a file to choose and the terms.</summary>
public sealed class ProjectTranslatorModel : TranslatorEditorModel
{
	readonly TranslationProjectView view;
	readonly Dictionary<string, TermRow> termRows = new(StringComparer.Ordinal);
	TranslatorRow? selectedRow;
	TermRow? selectedTerm;
	bool showsTerms = true, onlyTermsOfEntry = true, usesQueued;
	string newTerm = "", termMessage = "";
	int fileIndex;

	internal ProjectTranslatorModel(TranslationProjectView view)
	{
		this.view = view;
		Extensibility = TranslationsService.Extensibility;
		if (view.Workspace.XliffFolder != null) Filters = [.. Filters, StringParser.Parse("${res:Translator.Review.None}")];
		nameSource = !PropertyService.Contains(UserNameProperty) ? NameSource.None : Enum.TryParse(PropertyService.Get(UserNameSourceProperty, ""), out NameSource source) ? source : NameSource.User;
		Model.UserName = PropertyService.Get(UserNameProperty, Environment.UserName);
		if (nameSource < NameSource.GitHub) {
			account = SD.GetService<IGitHubAccount>();
			if (account != null) account.Changed += FindUserName;
			FindUserName(this, EventArgs.Empty);
		}
		Model.DescribeOrigin = origin => origin.Person.Length > 0 ? origin.Person : origin.Tool.Length > 0 ? origin.Tool : StringParser.Parse("${res:Translator.Origin.Unknown}");
		Model.DescribeReview = (level, reviewer) => level == ReviewLevel.Done && reviewer.Length > 0 ? StringParser.Format("${res:Translator.Review.By}", reviewer) : StringParser.Parse("${res:Translator.Review." + level + "}");
		Model.DescribeOther = other => StringParser.Parse("${res:Translator.Xliff.Conflict}") + "\n" + other;
		MarkReviewed = new AsyncCommand((_, _) => {
			SelectedRow?.MarkReviewed();
			return Task.CompletedTask;
		});
		MarkAndNext = new AsyncCommand((_, _) => {
			MarkAndGoOn();
			return Task.CompletedTask;
		});
		SkipToNext = new AsyncCommand((_, _) => {
			GoOn();
			return Task.CompletedTask;
		});
		OpenNoteLink = new AsyncCommand((_, _) => {
			if (NoteLink.Length > 0) SD.FileService.OpenFile(FileName.Create(NoteLink));
			return Task.CompletedTask;
		});
		OpenHelp = new AsyncCommand((_, _) => {
			SD.FileService.OpenFile(FileName.Create("https://opendevelop.net/manual/translation-projects"));
			return Task.CompletedTask;
		});
		var project = TranslationProjects.Find(view.Workspace.ProjectFile);
		settings = project?.Preferences;
		startHere = new NamePatterns(project?.GetEvaluatedProperty(NamePatterns.StartHereProperty));
		showsAllColumns = PropertyService.Get(AllColumnsProperty, false);
		AddTerm = new AsyncCommand((_, _) => {
			Add(NewTerm);
			return Task.CompletedTask;
		});
		RemoveTerm = new AsyncCommand((_, _) => {
			if (SelectedTerm is { } term) Remove(term);
			return Task.CompletedTask;
		});
		GoBack = new AsyncCommand((_, _) => {
			Back();
			return Task.CompletedTask;
		});
		PropertyChanged += (_, e) => {
			if (e.PropertyName == nameof(RowsVisibility)) NotifyRelated();
			else if (e.PropertyName is nameof(SelectedRow) or nameof(FilterIndex) or nameof(FileIndex) or nameof(HidesReviewed) or nameof(StartsHere)) KeepPlace();
		};
		ImportTerms = new AsyncCommand((_, _) => {
			var dialog = new OpenFileDialog { Filter = "TBX (*.tbx;*.xml)|*.tbx;*.xml" };
			if (dialog.ShowDialog(SD.Workbench.MainWindow) == true) Import(dialog.FileName);
			return Task.CompletedTask;
		});
	}

	const string UserNameProperty = "Translator.UserName", UserNameSourceProperty = "Translator.UserName.Source", AllColumnsProperty = "Translator.AllColumns";

	/// <summary>The user's settings of the project; null when it is not open.</summary>
	readonly Properties? settings;
	bool showsPlace;

	void KeepPlace()
	{
		// Loading selects nothing for a moment.
		if (!showsPlace || settings == null || selectedRow == null) return;
		new LastPlace(selectedRow.File.Name, selectedRow.Context, Model.FileName ?? "", FilterIndex, HidesReviewed, StartsHere).Keep(settings, view.Language);
	}

	/// <summary>Lists what was listed when the language was open last, and selects the entry of that time.</summary>
	void ShowLastPlace()
	{
		if (showsPlace || Model.AllRows.Count == 0) return;
		if (settings != null && LastPlace.Of(settings, view.Language) is { } last) {
			FilterIndex = last.Filter;
			FileIndex = Math.Max(0, Array.IndexOf(FileNames, last.File, 1));
			(HidesReviewed, StartsHere) = (last.HidesReviewed, last.StartsHere && !startHere.IsEmpty);
			SelectedRow = last.FindIn(Model.AllRows, Rows);
		}
		showsPlace = true;
	}

	// Where the name comes from, the best last. A name is kept, and only a better one replaces it.
	enum NameSource { None, Git, GitHub, User }
	NameSource nameSource;
	bool readsGitName;
	readonly IGitHubAccount? account;

	/// <summary>Takes the name of the GitHub account, or else that of the user's commits, so that nobody has to type it.</summary>
	async void FindUserName(object? sender, EventArgs e)
	{
		if (account?.DisplayName is { Length: > 0 } name) {
			SetUserName(name, NameSource.GitHub);
		} else if (nameSource == NameSource.None && !readsGitName && Path.GetDirectoryName(view.Workspace.ProjectFile) is { } folder) {
			readsGitName = true;
			SetUserName(await ICSharpCode.SharpDevelop.Services.GitStatusService.GetUserNameAsync(folder), NameSource.Git);
		}
	}

	void SetUserName(string name, NameSource source)
	{
		if (name.Length == 0 || source < nameSource) return;
		nameSource = source;
		PropertyService.Set(UserNameProperty, name);
		PropertyService.Set(UserNameSourceProperty, source.ToString());
		Model.UserName = name;
		RaiseNotifyPropertyChangedEvent(nameof(UserName));
		RaiseNotifyPropertyChangedEvent(nameof(UserNameTip));
	}

	/// <summary>What the name is for, and where it was found.</summary>
	public string UserNameTip => StringParser.Parse("${res:Translator.YourNameTip}") + (nameSource switch {
		NameSource.Git => "\n" + StringParser.Parse("${res:Translator.YourName.Git}"),
		NameSource.GitHub => "\n" + StringParser.Parse("${res:Translator.YourName.GitHub}"),
		_ => "",
	});

	internal void ForgetAccount()
	{
		if (account != null) account.Changed -= FindUserName;
	}

	/// <summary>Who translates and checks here, as the XLIFF file names this person.</summary>
	public string UserName {
		get => Model.UserName;
		set {
			value = (value ?? "").Trim();
			if (value.Length > 0 && value != Model.UserName) SetUserName(value, NameSource.User);
		}
	}

	/// <summary>Records that the user read the selected translation.</summary>
	public AsyncCommand MarkReviewed { get; }
	/// <summary>The same, and selects the next entry that nobody has checked.</summary>
	public AsyncCommand MarkAndNext { get; }
	/// <summary>Selects that entry without marking this one.</summary>
	public AsyncCommand SkipToNext { get; }

	/// <summary>Write what is being typed in the box of the selected entry, and in a cell of the list.</summary>
	internal Action CommitBox = () => { }, CommitCell = () => { }, WriteCell = () => { };
	internal void CommitEdits()
	{
		CommitCell();
		CommitBox();
	}

	/// <summary>The same for a save, after which the typing in the cell goes on.</summary>
	internal void WriteEdits()
	{
		WriteCell();
		CommitBox();
	}

	/// <summary>Whether there is still something to do for an entry: a translation, or somebody who checks it.</summary>
	static bool IsOpen(TranslatorRow row) => !row.IsReadOnly && (row.Level != ReviewLevel.Done || row.State != TranslationState.Translated);

	/// <summary>Whether <see cref="MarkAndNext"/> does something. An entry that is reviewed already is left as it is, and the next one is selected.</summary>
	public bool CanGoOn => selectedRow is { State: not TranslationState.Untranslated };

	internal void MarkAndGoOn()
	{
		CommitEdits();
		if (!CanGoOn) return;
		selectedRow!.MarkReviewed();
		GoOn();
	}

	/// <summary>Selects the next entry of the list with something to do, in the order that the list is sorted in, and after its end from
	/// its beginning. An entry that was marked stays in the list until the next filter, so that the place is not lost.</summary>
	internal void GoOn()
	{
		CommitEdits();
		var rows = CollectionViewSource.GetDefaultView(Rows).Cast<TranslatorRow>().ToList();
		var at = selectedRow == null ? -1 : rows.IndexOf(selectedRow);
		if (rows.Skip(at + 1).Concat(rows.Take(Math.Max(at, 0))).FirstOrDefault(IsOpen) is not { } next) return;
		Remember();
		SelectedRow = next;
	}

	/// <summary>Takes the translation of another entry over. Nobody has checked it here yet.</summary>
	internal void Use(TranslatorRow other)
	{
		CommitEdits();
		if (selectedRow != null) selectedRow.Translation = other.Translation;
	}

	bool showsAllColumns;
	public override bool ShowsAllColumns {
		get => showsAllColumns;
		set {
			if (!SetProperty(ref showsAllColumns, value)) return;
			PropertyService.Set(AllColumnsProperty, value);
			NotifyReplace();
			foreach (var name in new[] { nameof(FuzzyVisibility), nameof(AcceptVisibility) }) RaiseNotifyPropertyChangedEvent(name);
		}
	}

	public override string Progress => Model.HasOrigins ? StringParser.Format("${res:Translator.Review.Left}", Rows.Count(IsOpen), Rows.Count) : "";

	/// <summary>The file and the name of the selected entry, and what is noted about it.</summary>
	public string EntryText => selectedRow == null ? "" : selectedRow.File.Name + " \u203A " + selectedRow.Context;
	public string NoteText => selectedRow == null ? "" : Link.Replace(selectedRow.Notes, "").Trim().TrimEnd(':');
	public string NoteVisibility => NoteText.Length > 0 ? "Visible" : "Collapsed";
	/// <summary>What the selected entry has that is no ordinary text: an access key and placeholders. Null when it has neither.</summary>
	public string? SpecialTip {
		get {
			if (selectedRow == null) return null;
			var tips = new List<string>();
			if (RelatedEntries.WithoutAccessKey(selectedRow.Source) != selectedRow.Source) tips.Add(StringParser.Parse("${res:Translator.Tip.AccessKey}"));
			if (RelatedEntries.PlaceholdersOf(selectedRow.Source) is { Count: > 0 } placeholders) tips.Add(StringParser.Format("${res:Translator.Tip.Placeholder}", string.Join(" ", placeholders)));
			return tips.Count == 0 ? null : string.Join("\n", tips);
		}
	}
	/// <summary>The page that the note refers to, such as Microsoft's text.</summary>
	public string NoteLink => selectedRow == null ? "" : Link.Match(selectedRow.Notes).Value;
	public string NoteLinkVisibility => NoteLink.Length > 0 ? "Visible" : "Collapsed";
	public AsyncCommand OpenNoteLink { get; }
	/// <summary>Opens the manual's page about translation projects, which says how a translation is sent.</summary>
	public AsyncCommand OpenHelp { get; }
	static readonly Regex Link = new(@"https://\S+", RegexOptions.Compiled);
	public string OriginVisibility => Model.HasOrigins ? "Visible" : "Collapsed";
	public string WorkflowVisibility => Model.HasOrigins && !ShowsAllColumns && !IsPreviewing ? "Visible" : "Collapsed";
	// All columns show what the file keeps, the state and the review apart.
	public override string StateVisibility => Model.HasOrigins && !ShowsAllColumns ? "Collapsed" : DetailsVisibility;
	public string ReviewColumnVisibility => Model.HasOrigins && ShowsAllColumns && !IsPreviewing ? "Visible" : "Collapsed";
	public string OriginColumnVisibility => Model.HasOrigins && ShowsAllColumns && !IsPreviewing ? "Visible" : "Collapsed";
	private protected override void NotifyReplace()
	{
		base.NotifyReplace();
		RaiseNotifyPropertyChangedEvent(nameof(OriginColumnVisibility));
		RaiseNotifyPropertyChangedEvent(nameof(ReviewColumnVisibility));
		RaiseNotifyPropertyChangedEvent(nameof(WorkflowVisibility));
	}

	/// <summary>Shows the files of the language, after they were loaded.</summary>
	internal void Show(IReadOnlyList<TranslationFile> files, string error)
	{
		Error = error;
		var file = Model.FileName;
		SelectedRow = null;
		Model.Load(files);
		(related, places) = (null, null);
		visited.Clear();
		RaiseNotifyPropertyChangedEvent(nameof(BackVisibility));
		FileNames = [StringParser.Parse("${res:Translator.AllFiles}"), .. files.Select(f => f.Name)];
		RaiseNotifyPropertyChangedEvent(nameof(FileNames));
		FileIndex = Math.Max(0, files.ToList().FindIndex(f => f.Name == file) + 1);
		LoadGlossary();
		LoadReferences();
		Refresh();
		RaiseNotifyPropertyChangedEvent(nameof(TranslateVisibility));
		RaiseNotifyPropertyChangedEvent(nameof(OriginVisibility));
		RaiseNotifyPropertyChangedEvent(nameof(MarkVisibility));
		ShowLastPlace();
	}

	internal void ShowError(string message) => Error = message;

	protected override void OnEdited()
	{
		view.OnTranslationsEdited();
		QueueUses();
		QueueRelated();
	}

	protected override void SaveSettledReviews() => view.SaveSettledReviews();
	protected override string SummaryName => LanguageProgress.NameOf(view.Language);
	protected override string[] FindReferences() => view.Workspace.Languages.Where(l => l != view.Language).ToArray();
	// What a file has no translation for, or that it cannot be read, is told where that language is translated.
	protected override TranslatorModel OpenReference(string reference) => view.Workspace.Open(reference, null, new List<TranslationWorkspace.ReadError>());
	protected override void OpenLanguage(LanguageProgress language) => TranslationProjects.ShowLanguage(view.Workspace, language.Language);
	protected override Task<IReadOnlyList<LanguageProgress>> ReadLanguagesAsync()
	{
		var own = new LanguageProgress(view.Workspace.ProjectFile, view.Language, Model.Total, Model.TranslatedCount, Model.UntranslatedCount, Model.FuzzyCount, Model.ProblemCount) { Reviewed = Model.HasOrigins ? Model.ReviewedCount : null };
		return Task.Run<IReadOnlyList<LanguageProgress>>(() => view.Workspace.Progress().Languages.Select(l => l.Language == own.Language ? own : l).ToList());
	}

	// The terms are the project's; a file's own ones are still counted, but have no button here.
	public override string GlossaryVisibility => "Collapsed";
	protected override bool IsGlossary(string path) => false;
	protected override bool KeepsCapital => !MatchCase;

	protected override void LoadGlossary()
	{
		Model.Glossary = view.Termbase?.GlossaryFor(view.Language) ?? new TranslationGlossary("");
		UpdateTerms();
	}

	bool hidesReviewed;

	/// <summary>Whether the entries that a person has checked are left out of the list, together with every filter. One that needs to be
	/// checked again, because its source was changed, stays. An entry that is marked as reviewed goes with the next filter, not under the mouse.</summary>
	public bool HidesReviewed {
		get => hidesReviewed;
		set { if (SetProperty(ref hidesReviewed, value)) ListAgain(); }
	}

	readonly NamePatterns startHere;
	bool startsHere;

	/// <summary>Whether only the texts are listed that the project puts forward for a first round, together with every filter.</summary>
	public bool StartsHere {
		get => startsHere;
		set { if (SetProperty(ref startsHere, value)) ListAgain(); }
	}

	public string StartHereVisibility => startHere.IsEmpty ? "Collapsed" : "Visible";

	void ListAgain()
	{
		Model.CancelReplacements();
		var row = SelectedRow;
		Refresh();
		if (row != null && Rows.Contains(row)) SelectedRow = row;
	}

	protected override bool IsListed(TranslatorRow row) => (!hidesReviewed || row.Level != ReviewLevel.Done || row.State != TranslationState.Translated) && (!startsHere || startHere.Matches(row.Context));

	// What is hidden is replaced only when the user says so.
	internal override void Preview()
	{
		base.Preview();
		foreach (var row in Model.Replacements ?? []) if (!IsListed(row)) row.IsReplacementSelected = false;
	}

	public string[] FileNames { get; private set; } = [];

	/// <summary>The file whose entries are listed; 0 for those of all.</summary>
	public int FileIndex {
		get => fileIndex;
		set {
			// The box says -1 while its items are replaced.
			if (value < 0 || value >= FileNames.Length) return;
			SetProperty(ref fileIndex, value);
			var name = value == 0 ? null : FileNames[value];
			if (Model.FileName == name) return;
			Model.FileName = name;
			Model.CancelReplacements();
			Refresh();
		}
	}

	public override TranslatorRow? SelectedRow {
		get => selectedRow;
		set {
			if (selectedRow == value) return;
			CommitBox();
			if (selectedRow != null) selectedRow.PropertyChanged -= SelectedRowChanged;
			selectedRow = value;
			if (selectedRow != null) selectedRow.PropertyChanged += SelectedRowChanged;
			foreach (var name in new[] { nameof(SelectedRow), nameof(EntryText), nameof(NoteText), nameof(NoteVisibility), nameof(NoteLink), nameof(NoteLinkVisibility), nameof(SpecialTip), nameof(CanGoOn) }) RaiseNotifyPropertyChangedEvent(name);
			if (onlyTermsOfEntry) ListTerms();
			QueueRelated();
		}
	}

	// The diagram and the menu show the translation as it is now.
	void SelectedRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(TranslatorRow.Translation)) QueueRelated();
		else if (e.PropertyName == nameof(TranslatorRow.State)) RaiseNotifyPropertyChangedEvent(nameof(CanGoOn));
	}

	RelatedEntries? related;
	Task<TextPlaces>? places;
	bool showsRelated = true, relatedQueued;
	GridLength relatedHeight = new(400);
	readonly Stack<(TranslatorRow Row, int File, int Filter, string Search, string? Concept, bool HidesReviewed, bool StartsHere)> visited = new();

	/// <summary>The entries whose translations help to judge that of the selected one.</summary>
	public ObservableCollection<RelatedRow> Related { get; } = new();

	/// <summary>Where the program shows the selected entry; empty when no place is known, and while <see cref="PlacesMessage"/> says why.</summary>
	public ObservableCollection<PlaceRow> Places { get; } = new();
	public string PlacesMessage { get; private set; } = "";
	public string PlacesMessageVisibility => PlacesMessage.Length > 0 ? "Visible" : "Collapsed";
	public string PlacesVisibility => Places.Count > 0 || PlacesMessage.Length > 0 ? "Visible" : "Collapsed";

	/// <summary>Whether the related entries and the places of the selected entry are shown below the list.</summary>
	public bool ShowsRelated {
		get => showsRelated;
		set {
			if (!SetProperty(ref showsRelated, value)) return;
			NotifyRelated();
			QueueRelated();
		}
	}

	bool showsDiagram = true;

	/// <summary>Whether the related entries are drawn as a diagram, and not listed.</summary>
	public bool ShowsDiagram {
		get => showsDiagram;
		set {
			if (!SetProperty(ref showsDiagram, value)) return;
			NotifyDiagram();
		}
	}

	// Without a related entry neither is shown.
	public string DiagramVisibility => showsDiagram && Related.Count > 0 ? "Visible" : "Collapsed";
	public string RelatedListVisibility => !showsDiagram && Related.Count > 0 ? "Visible" : "Collapsed";
	void NotifyDiagram()
	{
		RaiseNotifyPropertyChangedEvent(nameof(DiagramVisibility));
		RaiseNotifyPropertyChangedEvent(nameof(RelatedListVisibility));
	}

	/// <summary>The related entries, or a text of them, are other ones now.</summary>
	internal event EventHandler? RelatedListed;

	/// <summary>The preferred translation of a term of the selected entry, or "".</summary>
	internal string TranslationOfTerm(string term)
		=> selectedRow?.Terms.FirstOrDefault(t => t.Source == term) is { } found && termRows.TryGetValue(found.ConceptId, out var row) ? row.Preferred : "";

	void NotifyRelated()
	{
		RaiseNotifyPropertyChangedEvent(nameof(RelatedVisibility));
		RaiseNotifyPropertyChangedEvent(nameof(MarkVisibility));
		RaiseNotifyPropertyChangedEvent(nameof(RelatedHeight));
	}

	// The part below the list has the button for this itself.
	public string MarkVisibility => Model.HasOrigins && RelatedVisibility != "Visible" ? "Visible" : "Collapsed";
	public string RelatedVisibility => showsRelated && !ShowsLanguages ? "Visible" : "Collapsed";

	/// <summary>The height of the part below the list, which the user can change.</summary>
	public GridLength RelatedHeight {
		get => showsRelated && !ShowsLanguages ? relatedHeight : new GridLength(0);
		set { if (showsRelated && !ShowsLanguages && value.IsAbsolute && value.Value > 0) relatedHeight = value; }
	}

	// Moving through the list with a held key does not look for each entry on the way.
	void QueueRelated()
	{
		if (relatedQueued) return;
		relatedQueued = true;
		Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
			relatedQueued = false;
			ListRelated();
		}));
	}

	internal void ListRelated()
	{
		Related.Clear();
		if (showsRelated && selectedRow != null) {
			related ??= new RelatedEntries(Model.AllRows);
			foreach (var entry in related.Of(selectedRow)) Related.Add(new RelatedRow(entry, GoTo, Use));
		}
		NotifyDiagram();
		RelatedListed?.Invoke(this, EventArgs.Empty);
		ListPlaces();
	}

	void ListPlaces()
	{
		Places.Clear();
		PlacesMessage = "";
		MenuOfEntry = null;
		if (showsRelated && selectedRow != null) {
			places ??= FindPlacesAsync();
			if (places.IsCompletedSuccessfully) {
				var texts = Model.AllRows.GroupBy(r => r.Context, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Source, StringComparer.Ordinal);
				MenuOfEntry = places.Result.MenuOf(selectedRow.Context);
				foreach (var place in places.Result.Of(selectedRow.Context).Take(3)) Places.Add(new PlaceRow(place, texts));
			} else {
				PlacesMessage = places.IsFaulted ? places.Exception!.GetBaseException().Message : StringParser.Parse("${res:Translator.Places.Searching}");
			}
		}
		RaiseNotifyPropertyChangedEvent(nameof(PlacesMessage));
		RaiseNotifyPropertyChangedEvent(nameof(PlacesMessageVisibility));
		RaiseNotifyPropertyChangedEvent(nameof(PlacesVisibility));
		PlacesListed?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>The menu that has the selected entry, or null.</summary>
	internal MenuPlace? MenuOfEntry { get; private set; }
	internal event EventHandler? PlacesListed;
	internal TranslatorRow? RowOf(string name) => Model.AllRows.FirstOrDefault(r => r.Context == name);

	/// <summary>The search in the sources, for the actions of DevFlow to wait for.</summary>
	internal Task PlacesFound => places ?? Task.CompletedTask;

	sealed record PlaceSearch(string Root, HashSet<string> Names, Task<TextPlaces> Task);
	static PlaceSearch? lastSearch;

	static string? MenuPathOf(string placement)
		=> typeof(CommandPlacement.KnownPlacements).GetProperty(placement)?.GetValue(null) is CommandPlacement { IsToolBar: false } menu ? menu.AddInTreePath : null;

	Task<TextPlaces> FindPlacesAsync()
	{
		var names = Model.AllRows.Select(r => r.Context).ToHashSet(StringComparer.Ordinal);
		var root = TextPlaces.RootOf(view.Workspace.ProjectFile, view.Workspace.Sources.Select(s => s.Path));
		// The other languages of the project have the same texts.
		if (lastSearch is not { Task.IsFaulted: false } last || last.Root != root || !last.Names.SetEquals(names)) lastSearch = last = new(root, names, Task.Run(() => TextPlaces.Find(root, names, MenuPathOf)));
		var search = last.Task;
		search.ContinueWith(_ => SD.MainThread.InvokeAsyncAndForget(() => { if (places == search) ListPlaces(); }), TaskScheduler.Default);
		return search;
	}

	public AsyncCommand GoBack { get; }
	public string BackVisibility => visited.Count > 0 ? "Visible" : "Collapsed";

	/// <summary>Selects an entry. When the list does not have it, the list shows all entries; <see cref="Back"/> brings back what it showed.</summary>
	internal void GoTo(TranslatorRow row)
	{
		Remember();
		if (!Rows.Contains(row)) {
			Show(TranslationFilter.All, "");
			FileIndex = 0;
			if (ShowsTermEntries) ListEntries(null);
			if (!IsListed(row)) (HidesReviewed, StartsHere) = (false, false);
		}
		SelectedRow = row;
	}

	void Remember()
	{
		if (selectedRow != null) visited.Push((selectedRow, FileIndex, FilterIndex, Search, Model.ConceptId, HidesReviewed, StartsHere));
		RaiseNotifyPropertyChangedEvent(nameof(BackVisibility));
	}

	internal void Back()
	{
		if (!visited.TryPop(out var last)) return;
		(Search, FilterIndex, FileIndex) = (last.Search, last.Filter, last.File);
		if (Model.ConceptId != last.Concept) ListEntries(last.Concept);
		(HidesReviewed, StartsHere) = (last.HidesReviewed, last.StartsHere);
		// It may have been done since then.
		if (!Rows.Contains(last.Row)) HidesReviewed = false;
		if (!Rows.Contains(last.Row)) Show(TranslationFilter.All, "");
		SelectedRow = last.Row;
		RaiseNotifyPropertyChangedEvent(nameof(BackVisibility));
	}

	public ObservableCollection<TermRow> Terms { get; } = new();
	internal IEnumerable<TermRow> AllTerms => termRows.Values;

	public bool ShowsTerms {
		get => showsTerms;
		set { if (SetProperty(ref showsTerms, value)) RaiseNotifyPropertyChangedEvent(nameof(TermsVisibility)); }
	}

	public string TermsVisibility => showsTerms ? "Visible" : "Collapsed";

	/// <summary>Whether only the terms of the selected entry are listed; without a selected entry it is all of them.</summary>
	public bool OnlyTermsOfEntry {
		get => onlyTermsOfEntry;
		set { if (SetProperty(ref onlyTermsOfEntry, value)) ListTerms(); }
	}

	public TermRow? SelectedTerm {
		get => selectedTerm;
		set {
			// Listing the entries of a term keeps it while the list of terms changes with the selected entry.
			if (value == null && ShowsTermEntries || !SetProperty(ref selectedTerm, value)) return;
			RaiseNotifyPropertyChangedEvent(nameof(TermVisibility));
			if (ShowsTermEntries) ListEntries(value?.Concept.Id);
		}
	}

	public string TermVisibility => selectedTerm != null ? "Visible" : "Collapsed";

	/// <summary>Whether only the entries with the selected term are listed.</summary>
	public bool ShowsTermEntries {
		get => Model.ConceptId != null;
		set { if (value != ShowsTermEntries) ListEntries(value ? selectedTerm?.Concept.Id : null); }
	}

	void ListEntries(string? conceptId)
	{
		Model.ConceptId = conceptId;
		Model.CancelReplacements();
		Refresh();
		RaiseNotifyPropertyChangedEvent(nameof(ShowsTermEntries));
	}

	public string NewTerm { get => newTerm; set => SetProperty(ref newTerm, value ?? ""); }
	public string TermMessage { get => termMessage; private set => SetProperty(ref termMessage, value); }
	public AsyncCommand AddTerm { get; }
	public AsyncCommand RemoveTerm { get; }
	public AsyncCommand ImportTerms { get; }

	internal IReadOnlyList<Term> SourceTerms(TermConcept concept) => concept.In(view.Workspace.SourceLanguage);
	internal IReadOnlyList<Term> TranslatedTerms(TermConcept concept) => concept.In(view.Language);

	/// <summary>Adds a term, or goes to the one there is, also when that is of a project referred to: a word is decided in one place.</summary>
	internal TermRow? Add(string word)
	{
		word = word.Trim();
		if (word.Length == 0 || view.Termbase is not { } termbase) return null;
		var known = InReference(word)?.Id ?? termbase.Concepts.FirstOrDefault(c => Has(c, word))?.Id;
		var id = known ?? termbase.Add(word);
		if (known == null) TermsChanged();
		NewTerm = "";
		OnlyTermsOfEntry = false;
		return SelectedTerm = termRows[id];
	}

	bool Has(TermConcept concept, string word) => SourceTerms(concept).Any(t => t.Status != TermStatus.Deprecated && string.Equals(t.Text, word, StringComparison.OrdinalIgnoreCase));

	/// <summary>The term of a project referred to that has a word, with the name of that project.</summary>
	(string Id, string Project)? InReference(string word)
	{
		foreach (var reference in view.Termbase?.References ?? [])
			if (reference.Terms.Concepts.FirstOrDefault(c => Has(c, word)) is { } concept) return (reference.IdOf(concept.Id), reference.Name);
		return null;
	}

	internal void Remove(TermRow term)
	{
		if (term.IsReadOnly) return;
		ShowsTermEntries = false;
		SelectedTerm = null;
		view.Termbase!.Remove(term.Concept.Id);
		TermsChanged();
	}

	internal void ChangeSource(TermRow term, string[] words)
	{
		// A term is found by it.
		if (words.Length == 0 || term.IsReadOnly) {
			term.Update(term.Concept, term.Count, term.WrongCount);
			return;
		}
		var old = SourceTerms(term.Concept);
		if (words.SequenceEqual(old.Where(t => t.Status != TermStatus.Deprecated).Select(t => t.Text))) return;
		if (words.Select(InReference).FirstOrDefault(r => r != null) is { } taken) {
			term.Update(term.Concept, term.Count, term.WrongCount);
			TermMessage = StringParser.Format("${res:Translator.Terms.From}", taken.Project);
			return;
		}
		view.Termbase!.SetTerms(term.Concept.Id, view.Workspace.SourceLanguage, words.Select((w, i) => new Term(w, i == 0 ? TermStatus.Preferred : TermStatus.Admitted))
			.Concat(old.Where(t => t.Status == TermStatus.Deprecated && !words.Contains(t.Text))).ToList());
		TermsChanged();
	}

	internal void ChangeDefinition(TermRow term, string definition)
	{
		if (term.IsReadOnly) return;
		view.Termbase!.SetDefinition(term.Concept.Id, definition);
		TermsChanged();
	}

	internal void ChangeTerms(TermRow term, IReadOnlyList<Term> terms)
	{
		if (term.IsReadOnly) return;
		var old = TranslatedTerms(term.Concept).FirstOrDefault(t => t.Status == TermStatus.Preferred)?.Text;
		view.Termbase!.SetTerms(term.Concept.Id, view.Language, terms);
		TermsChanged();
		if (old != null && terms.FirstOrDefault(t => t.Status == TermStatus.Preferred)?.Text is { } preferred && preferred != old) PreviewTerm(term, old, preferred);
	}

	/// <summary>Lists the entries that have the old translation of a term, with the new one as a replacement to agree to.</summary>
	void PreviewTerm(TermRow term, string old, string preferred)
	{
		SelectedTerm = term;
		HidesReviewed = false;
		Show(TranslationFilter.All, "");
		FileIndex = 0;
		ListEntries(term.Concept.Id);
		(MatchCase, Find, ReplaceWith) = (false, old, preferred);
		IsReplacing = true;
		Preview();
	}

	internal int Import(string path)
	{
		if (view.Termbase is not { } termbase) return 0;
		try {
			var count = termbase.Import(new Termbase(File.ReadAllText(path), view.Workspace.SourceLanguage), Termbase.UsedIn(Model.AllRows.Select(r => r.Source)), view.Workspace.Languages);
			if (count > 0) TermsChanged();
			TermMessage = StringParser.Format("${res:Translator.Terms.Imported}", count, Path.GetFileName(path));
			return count;
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) {
			TermMessage = Path.GetFileName(path) + ": " + ex.Message;
			return 0;
		}
	}

	void TermsChanged()
	{
		TermMessage = "";
		view.OnTermsEdited();
		Model.CancelReplacements();
		var row = SelectedRow;
		LoadGlossary();
		Refresh();
		if (row != null && Rows.Contains(row)) SelectedRow = row;
	}

	// The counts follow the edits, not every key.
	void QueueUses()
	{
		if (usesQueued) return;
		usesQueued = true;
		Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
			usesQueued = false;
			UpdateTerms();
		}));
	}

	void UpdateTerms()
	{
		var uses = Model.TermUses().ToDictionary(u => u.Term.ConceptId, StringComparer.Ordinal);
		var concepts = (view.Termbase?.Concepts ?? []).Select(c => (Concept: c, Origin: ""))
			.Concat((view.Termbase?.References ?? []).SelectMany(r => r.Terms.Concepts.Select(c => (Concept: c with { Id = r.IdOf(c.Id) }, Origin: r.Name)))).ToList();
		foreach (var id in termRows.Keys.Except(concepts.Select(c => c.Concept.Id)).ToList()) termRows.Remove(id);
		foreach (var (concept, origin) in concepts) {
			if (!termRows.TryGetValue(concept.Id, out var row)) termRows[concept.Id] = row = new TermRow(this, concept, origin);
			var use = uses.GetValueOrDefault(concept.Id);
			row.Update(concept, use?.Count ?? 0, use?.WrongCount ?? 0);
		}
		ListTerms();
	}

	void ListTerms()
	{
		var listed = termRows.Values.OrderBy(t => t.Source, StringComparer.CurrentCultureIgnoreCase).AsEnumerable();
		if (onlyTermsOfEntry && selectedRow != null) {
			var ids = selectedRow.Terms.Select(t => t.ConceptId).ToHashSet(StringComparer.Ordinal);
			listed = listed.Where(t => ids.Contains(t.Concept.Id));
		}
		var rows = listed.ToList();
		if (rows.SequenceEqual(Terms)) return;
		var selected = selectedTerm;
		Terms.Clear();
		foreach (var row in rows) Terms.Add(row);
		SelectedTerm = selected != null && rows.Contains(selected) ? selected : null;
		RaiseNotifyPropertyChangedEvent(nameof(SelectedTerm));
	}

	/// <summary>The translator's markup with the parts of a project.</summary>
	internal static string Xaml => TranslatorEditor.Xaml
		.Replace("<!-- project: filter -->", """
			<ComboBox x:Name="FileBox" Style="{DynamicResource {x:Type ComboBox}}" VerticalAlignment="Center" MinWidth="120" MaxWidth="200" Margin="1,0,4,0" ItemsSource="{Binding FileNames}" SelectedIndex="{Binding FileIndex}"
			          ToolTip="${res:Translator.File}" AutomationProperties.Name="${res:Translator.File}" />
			""")
		.Replace("<!-- project: buttons -->", """
			<ToggleButton x:Name="HideReviewedBox" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.HideReviewed}" IsChecked="{Binding HidesReviewed}" Visibility="{Binding OriginVisibility}">
			  <StackPanel Orientation="Horizontal">
			    <Image Source="{core:GetBitmap Icons.16x16.Filter}" Style="{StaticResource Icon}" />
			    <TextBlock Text="${res:Translator.HideReviewed}" Style="{StaticResource Caption}" />
			  </StackPanel>
			</ToggleButton>
			<ToggleButton x:Name="StartHereBox" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.StartHere.Tip}" AutomationProperties.Name="${res:Translator.StartHere}" IsChecked="{Binding StartsHere}" Visibility="{Binding StartHereVisibility}">
			  <StackPanel Orientation="Horizontal">
			    <Image Source="{core:GetBitmap Icons.16x16.StartPoint}" Style="{StaticResource Icon}" />
			    <TextBlock Text="${res:Translator.StartHere}" Style="{StaticResource Caption}" />
			  </StackPanel>
			</ToggleButton>
			""")
		.Replace("<!-- project: actions -->", """
			<Button x:Name="BackButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Related.Back}" Command="{Binding GoBack}" Visibility="{Binding BackVisibility}">
			  <Image Source="{core:GetBitmap Icons.16x16.Backwards}" Style="{StaticResource Icon}" />
			</Button>
			<Button x:Name="MarkReviewedButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Review.MarkTip}" AutomationProperties.Name="${res:Translator.Review.Mark}"
			        Command="{Binding MarkReviewed}" IsEnabled="{Binding SelectedRow.CanMarkReviewed, FallbackValue=False}" Visibility="{Binding MarkVisibility}">
			  <Image Source="{core:GetBitmap Icons.16x16.StatusOKOutline}" Style="{StaticResource Icon}" />
			</Button>
			""")
		.Replace("<!-- project: view -->", """
			<ToggleButton x:Name="AllColumnsButton" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.AllColumns}" IsChecked="{Binding ShowsAllColumns}">
			  <Image Source="{core:GetBitmap Icons.16x16.ColumnSettings}" Style="{StaticResource Icon}" />
			</ToggleButton>
			<ToggleButton x:Name="RelatedButton" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.Details}" IsChecked="{Binding ShowsRelated}">
			  <Image Source="{core:GetBitmap Icons.16x16.ShowDetailsPane}" Style="{StaticResource Icon}" />
			</ToggleButton>
			<ToggleButton x:Name="DiagramButton" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.Related.Diagram}" IsChecked="{Binding ShowsDiagram}" Visibility="{Binding RelatedVisibility}">
			  <Image Source="{core:GetBitmap Icons.16x16.Diagram}" Style="{StaticResource Icon}" />
			</ToggleButton>
			<ToggleButton x:Name="TermsButton" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.Terms}" IsChecked="{Binding ShowsTerms}">
			  <StackPanel Orientation="Horizontal">
			    <Image Source="{core:GetBitmap Icons.16x16.Dictionary}" Style="{StaticResource Icon}" />
			    <TextBlock Text="${res:Translator.Terms}" Style="{StaticResource Caption}" />
			  </StackPanel>
			</ToggleButton>
			""")
		.Replace("<!-- project: hint -->", """
			<DockPanel x:Name="HintPanel" DockPanel.Dock="Top" Margin="8,2,8,4" Visibility="{Binding OriginVisibility}">
			  <Grid x:Name="UserNamePanel" DockPanel.Dock="Right" Margin="16,0,0,0" VerticalAlignment="Center">
			    <TextBox x:Name="UserNameBox" Width="120" Padding="20,1,2,1" VerticalContentAlignment="Center" Text="{Binding UserName, UpdateSourceTrigger=LostFocus}" ToolTip="{Binding UserNameTip, Mode=OneWay}"
			             AutomationProperties.Name="${res:Translator.YourName}" />
			    <Image Source="{core:GetBitmap Icons.16x16.User}" Style="{StaticResource Icon}" HorizontalAlignment="Left" Margin="3,0,0,0" Opacity="0.8" IsHitTestVisible="False" />
			  </Grid>
			  <TextBlock x:Name="HelpText" DockPanel.Dock="Right" VerticalAlignment="Center" Margin="16,0,0,0"><Hyperlink Command="{Binding OpenHelp}" Foreground="{DynamicResource EditorHyperlinkForeground}"><Run Text="${res:Translator.Hint.Send}" /></Hyperlink></TextBlock>
			  <TextBlock x:Name="HintText" Text="${res:Translator.State.Next.ToReview}" TextTrimming="CharacterEllipsis" ToolTip="${res:Translator.State.Next.ToReview}" Opacity="0.85" VerticalAlignment="Center" />
			</DockPanel>
			""")
		.Replace("<!-- project: column -->", """
			<DataGridTemplateColumn x:Name="WorkflowColumn" Header="${res:MainWindow.Windows.Debug.Processes.State}" Width="120" MinWidth="98" IsReadOnly="True" CanUserSort="True" SortMemberPath="State"
			                        CellTemplate="{StaticResource WorkflowCell}" Visibility="{Binding DataContext.WorkflowVisibility, Source={x:Reference ColumnSettings}}" />
			<DataGridTemplateColumn Header="${res:Translator.File}" Width="0.5*" MinWidth="60" IsReadOnly="True" SortMemberPath="File.Name"
			                        Visibility="{Binding DataContext.MoreVisibility, Source={x:Reference ColumnSettings}}">
			  <DataGridTemplateColumn.CellTemplate>
			    <DataTemplate><TextBlock Text="{Binding File.Name, Mode=OneWay}" TextTrimming="CharacterEllipsis" ToolTip="{Binding File.Name, Mode=OneWay}" Opacity="0.75" Margin="4,2,4,2" /></DataTemplate>
			  </DataGridTemplateColumn.CellTemplate>
			</DataGridTemplateColumn>
			<DataGridTemplateColumn Header="${res:Translator.Origin}" Width="0.4*" MinWidth="60" IsReadOnly="True" SortMemberPath="OriginText"
			                        Visibility="{Binding DataContext.OriginColumnVisibility, Source={x:Reference ColumnSettings}}">
			  <DataGridTemplateColumn.CellTemplate>
			    <DataTemplate><TextBlock Text="{Binding OriginText, Mode=OneWay}" TextWrapping="Wrap" Opacity="0.75" Margin="4,2,4,2" /></DataTemplate>
			  </DataGridTemplateColumn.CellTemplate>
			</DataGridTemplateColumn>
			<DataGridTemplateColumn Header="${res:Translator.Review}" Width="0.4*" MinWidth="98" IsReadOnly="True" SortMemberPath="ReviewText"
			                        Visibility="{Binding DataContext.ReviewColumnVisibility, Source={x:Reference ColumnSettings}}">
			  <DataGridTemplateColumn.CellTemplate>
			    <DataTemplate><Border Style="{StaticResource ReviewLabel}"><TextBlock Text="{Binding ReviewText, Mode=OneWay}" TextWrapping="WrapWithOverflow" /></Border></DataTemplate>
			  </DataGridTemplateColumn.CellTemplate>
			</DataGridTemplateColumn>
			""")
		.Replace("<!-- project: rows -->", """
			<Grid.RowDefinitions>
			  <RowDefinition MinHeight="100" />
			  <RowDefinition Height="Auto" />
			  <RowDefinition Height="{Binding RelatedHeight, Mode=TwoWay}" />
			</Grid.RowDefinitions>
			""")
		.Replace("<!-- project: below -->", """
			<GridSplitter x:Name="RelatedSplitter" Grid.Row="1" Height="5" HorizontalAlignment="Stretch" Background="Transparent" Visibility="{Binding RelatedVisibility}" />
			<DockPanel x:Name="RelatedPanel" Grid.Row="2" Visibility="{Binding RelatedVisibility}">
			  <Grid x:Name="EditorPanel" DockPanel.Dock="Top" Margin="8,2,8,6">
			    <Grid.ColumnDefinitions><ColumnDefinition Width="*" /><ColumnDefinition Width="8" /><ColumnDefinition Width="*" /></Grid.ColumnDefinitions>
			    <Grid.RowDefinitions><RowDefinition Height="Auto" /><RowDefinition Height="Auto" /><RowDefinition Height="Auto" /></Grid.RowDefinitions>
			    <TextBlock Text="${res:Translator.Source}" FontWeight="SemiBold" VerticalAlignment="Bottom" Margin="0,0,0,3" />
			    <DockPanel Grid.Column="2" Margin="0,0,0,1">
			      <StackPanel DockPanel.Dock="Right" Orientation="Horizontal">
			        <Button x:Name="MarkAndNextButton" Style="{StaticResource MainButton}" ToolTip="${res:Translator.Review.MarkAndNextTip}" Command="{Binding MarkAndNext}"
			                IsEnabled="{Binding CanGoOn}" Visibility="{Binding OriginVisibility}">
			          <StackPanel Orientation="Horizontal">
			            <TextBlock Text="${res:Translator.Review.MarkAndNext}" FontWeight="SemiBold" VerticalAlignment="Center" />
			            <TextBlock Text="Ctrl+Enter" Opacity="0.85" Margin="8,0,0,0" VerticalAlignment="Center" />
			          </StackPanel>
			        </Button>
			        <Button x:Name="SkipButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Review.SkipTip}" Command="{Binding SkipToNext}">
			          <StackPanel Orientation="Horizontal">
			            <Image Source="{core:GetBitmap Icons.16x16.GoToNext}" Style="{StaticResource Icon}" />
			            <TextBlock Text="${res:Translator.Review.Skip}" Style="{StaticResource Caption}" />
			          </StackPanel>
			        </Button>
			      </StackPanel>
			      <TextBlock Text="${res:Translator.Translation}" FontWeight="SemiBold" VerticalAlignment="Bottom" Margin="0,0,0,3" />
			      <TextBlock x:Name="ProgressText" Text="{Binding Progress}" Opacity="0.75" TextTrimming="CharacterEllipsis" ToolTip="{Binding Progress}" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="12,0,10,0" />
			    </DockPanel>
			    <TextBox x:Name="SourceBox" Grid.Row="1" Text="{Binding SelectedRow.Source, Mode=OneWay}" IsReadOnly="True" TextWrapping="Wrap" FontSize="14" Padding="4" MinHeight="48" MaxHeight="120" VerticalScrollBarVisibility="Auto"
			             ToolTip="{Binding SpecialTip, Mode=OneWay}" AutomationProperties.Name="${res:Translator.Source}" />
			    <TextBox x:Name="TranslationBox" Grid.Row="1" Grid.Column="2" Text="{Binding SelectedRow.Translation, UpdateSourceTrigger=PropertyChanged, Delay=500}" IsReadOnly="{Binding SelectedRow.IsReadOnly, Mode=OneWay, FallbackValue=True}"
			             ToolTip="{Binding SpecialTip, Mode=OneWay}" AcceptsReturn="True" TextWrapping="Wrap" FontSize="14" Padding="4" MinHeight="48" MaxHeight="120" VerticalScrollBarVisibility="Auto" AutomationProperties.Name="${res:Translator.Translation}" />
			    <StackPanel Grid.Row="2" Margin="0,3,0,0">
			      <TextBlock x:Name="EntryText" Text="{Binding EntryText, Mode=OneWay}" TextWrapping="Wrap" Opacity="0.75" />
			      <TextBlock x:Name="NoteText" Text="{Binding NoteText, Mode=OneWay}" TextWrapping="Wrap" Visibility="{Binding NoteVisibility}" />
			      <TextBlock x:Name="NoteLinkText" TextTrimming="CharacterEllipsis" Visibility="{Binding NoteLinkVisibility}"><Hyperlink Command="{Binding OpenNoteLink}" Foreground="{DynamicResource EditorHyperlinkForeground}"><Run Text="{Binding NoteLink, Mode=OneWay}" /></Hyperlink></TextBlock>
			    </StackPanel>
			    <TextBlock x:Name="ProblemText" Grid.Row="2" Grid.Column="2" Margin="0,3,0,0" DataContext="{Binding SelectedRow}" Text="{Binding ProblemText, Mode=OneWay}" Style="{StaticResource ProblemText}" />
			  </Grid>
			  <Border x:Name="PlacesPanel" DockPanel.Dock="Top" Visibility="{Binding PlacesVisibility}" Margin="8,2,8,6" Padding="8,4,8,4" CornerRadius="4" Background="#223399FF" BorderBrush="#603399FF" BorderThickness="1">
			  <DockPanel>
			    <TextBlock Text="${res:Translator.Places}" FontWeight="SemiBold" Margin="0,4,8,0" />
			    <StackPanel>
			      <TextBlock x:Name="PlacesText" Text="{Binding PlacesMessage}" Margin="0,4,0,0" Visibility="{Binding PlacesMessageVisibility}" />
			      <ItemsControl x:Name="PlacesList" ItemsSource="{Binding Places}" Focusable="False">
			        <ItemsControl.ItemTemplate>
			          <DataTemplate>
			            <DockPanel>
			              <Button Style="{StaticResource IconButton}" Margin="0,0,4,0" ToolTip="${res:Translator.Places.Open}" Command="{Binding Open}">
			                <Image Source="{core:GetBitmap Icons.16x16.OpenFile}" Style="{StaticResource Icon}" />
			              </Button>
			              <TextBlock Text="{Binding Text, Mode=OneWay}" ToolTip="{Binding Source, Mode=OneWay}" TextWrapping="Wrap" VerticalAlignment="Center" />
			            </DockPanel>
			          </DataTemplate>
			        </ItemsControl.ItemTemplate>
			      </ItemsControl>
			    </StackPanel>
			  </DockPanel>
			  </Border>
			  <ContentControl x:Name="MenuHost" DockPanel.Dock="Right" MaxWidth="312" Focusable="False" />
			  <Grid>
			  <ContentControl x:Name="DiagramHost" Focusable="False" HorizontalContentAlignment="Stretch" VerticalContentAlignment="Stretch" Visibility="{Binding DiagramVisibility}" />
			  <DataGrid x:Name="RelatedGrid" Visibility="{Binding RelatedListVisibility}" AutoGenerateColumns="False" CanUserAddRows="False" CanUserDeleteRows="False" IsReadOnly="True" SelectionMode="Single" SelectionUnit="FullRow"
			            HeadersVisibility="Column" GridLinesVisibility="Horizontal" HorizontalGridLinesBrush="{DynamicResource Border}" ItemsSource="{Binding Related}">
			    <DataGrid.Columns>
			      <DataGridTemplateColumn Width="58" MinWidth="58">
			        <DataGridTemplateColumn.CellTemplate>
			          <DataTemplate>
			            <StackPanel Orientation="Horizontal">
			              <Button Style="{StaticResource IconButton}" Margin="2,1,2,1" ToolTip="${res:Translator.Related.Go}" Command="{Binding Go}"><Image Source="{core:GetBitmap Icons.16x16.GoToDefinition}" Style="{StaticResource Icon}" /></Button>
			              <Button Style="{StaticResource IconButton}" Margin="0,1,2,1" ToolTip="${res:Translator.Related.Use}" Command="{Binding Use}"><Image Source="{core:GetBitmap Icons.16x16.PasteReplace}" Style="{StaticResource Icon}" /></Button>
			            </StackPanel>
			          </DataTemplate>
			        </DataGridTemplateColumn.CellTemplate>
			      </DataGridTemplateColumn>
			      <DataGridTemplateColumn Header="${res:Translator.Related}" Width="0.5*" MinWidth="90" SortMemberPath="Relation">
			        <DataGridTemplateColumn.CellTemplate>
			          <DataTemplate><Border Style="{StaticResource RelationLabel}"><TextBlock Text="{Binding Relation, Mode=OneWay}" TextWrapping="WrapWithOverflow" /></Border></DataTemplate>
			        </DataGridTemplateColumn.CellTemplate>
			      </DataGridTemplateColumn>
			      <DataGridTemplateColumn Header="${res:Translator.Source}" Width="*" MinWidth="110" SortMemberPath="Row.Source">
			        <DataGridTemplateColumn.CellTemplate>
			          <DataTemplate><TextBlock Text="{Binding Row.Source, Mode=OneWay}" ToolTip="{Binding Row.Context, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
			        </DataGridTemplateColumn.CellTemplate>
			      </DataGridTemplateColumn>
			      <DataGridTemplateColumn Header="${res:Translator.Translation}" Width="1.2*" MinWidth="110" SortMemberPath="Row.Translation">
			        <DataGridTemplateColumn.CellTemplate>
			          <DataTemplate><TextBlock Text="{Binding Row.Translation, Mode=OneWay}" TextWrapping="Wrap" Margin="4,2,4,2" /></DataTemplate>
			        </DataGridTemplateColumn.CellTemplate>
			      </DataGridTemplateColumn>
			      <DataGridTemplateColumn Header="${res:MainWindow.Windows.Debug.Processes.State}" Width="0.5*" MinWidth="80" SortMemberPath="Row.ReviewText">
			        <DataGridTemplateColumn.CellTemplate>
			          <DataTemplate><ContentControl Focusable="False" Content="{Binding Row, Mode=OneWay}" ContentTemplate="{StaticResource WorkflowCell}" /></DataTemplate>
			        </DataGridTemplateColumn.CellTemplate>
			      </DataGridTemplateColumn>
			    </DataGrid.Columns>
			  </DataGrid>
			  </Grid>
			</DockPanel>
			""")
		.Replace("<!-- project: panel -->", """
			<DockPanel x:Name="TermsPanel" DockPanel.Dock="Right" Width="330" Margin="8,0,0,0" Visibility="{Binding TermsVisibility}">
			  <ToolBarTray DockPanel.Dock="Top" IsLocked="True" Background="Transparent" Margin="0,2,8,2">
			  <ToolBar x:Name="TermsToolBar" Background="Transparent">
			    <TextBox x:Name="NewTermBox" Style="{DynamicResource {x:Type TextBox}}" VerticalAlignment="Center" Width="160" Margin="1,0,4,0" Text="{Binding NewTerm, UpdateSourceTrigger=PropertyChanged}"
			             ToolTip="${res:Translator.Terms.Add}" AutomationProperties.Name="${res:Translator.Terms.Add}">
			      <TextBox.InputBindings><KeyBinding Key="Enter" Command="{Binding AddTerm}" /></TextBox.InputBindings>
			    </TextBox>
			    <Button x:Name="AddTermButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Terms.Add}" Command="{Binding AddTerm}">
			      <Image Source="{core:GetBitmap Icons.16x16.Add}" Style="{StaticResource Icon}" />
			    </Button>
			    <Button x:Name="ImportTermsButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Terms.Import}" Command="{Binding ImportTerms}">
			      <Image Source="{core:GetBitmap Icons.16x16.Import}" Style="{StaticResource Icon}" />
			    </Button>
			    <ToggleButton x:Name="TermsOfEntryButton" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.Terms.OfEntry}" IsChecked="{Binding OnlyTermsOfEntry}">
			      <Image Source="{core:GetBitmap Icons.16x16.Link}" Style="{StaticResource Icon}" />
			    </ToggleButton>
			  </ToolBar>
			  </ToolBarTray>
			  <StackPanel x:Name="TermPanel" DockPanel.Dock="Bottom" Margin="0,4,8,4" Visibility="{Binding TermVisibility}">
			    <WrapPanel>
			      <ToggleButton x:Name="TermEntriesButton" Style="{StaticResource IconToggle}" ToolTip="${res:Translator.Terms.ShowEntries}" IsChecked="{Binding ShowsTermEntries}">
			        <Image Source="{core:GetBitmap Icons.16x16.Filter}" Style="{StaticResource Icon}" />
			      </ToggleButton>
			      <Button x:Name="RemoveTermButton" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Terms.Remove}" Command="{Binding RemoveTerm}" IsEnabled="{Binding SelectedTerm.CanEdit, FallbackValue=False}">
			        <Image Source="{core:GetBitmap Icons.16x16.Trash}" Style="{StaticResource Icon}" />
			      </Button>
			    </WrapPanel>
			    <TextBlock x:Name="TermOriginText" Text="{Binding SelectedTerm.OriginText, Mode=OneWay}" TextWrapping="Wrap" FontStyle="Italic" Margin="0,0,0,4" Visibility="{Binding SelectedTerm.OriginVisibility, Mode=OneWay, FallbackValue=Collapsed}" />
			    <TextBlock Text="${res:Translator.Terms.Term}" />
			    <TextBox x:Name="TermSourceBox" Margin="0,0,0,4" Text="{Binding SelectedTerm.Source}" IsReadOnly="{Binding SelectedTerm.IsReadOnly, Mode=OneWay}" />
			    <TextBlock Text="${res:Translator.Terms.Preferred}" />
			    <TextBox x:Name="TermPreferredBox" Margin="0,0,0,4" Text="{Binding SelectedTerm.Preferred}" IsReadOnly="{Binding SelectedTerm.IsReadOnly, Mode=OneWay}" />
			    <TextBlock Text="${res:Translator.Terms.Admitted}" TextWrapping="Wrap" />
			    <TextBox x:Name="TermAdmittedBox" Margin="0,0,0,4" Text="{Binding SelectedTerm.Admitted}" IsReadOnly="{Binding SelectedTerm.IsReadOnly, Mode=OneWay}" />
			    <TextBlock Text="${res:Translator.Terms.Forms}" TextWrapping="Wrap" />
			    <TextBox x:Name="TermFormsBox" Margin="0,0,0,4" Text="{Binding SelectedTerm.Forms}" IsReadOnly="{Binding SelectedTerm.IsReadOnly, Mode=OneWay}" />
			    <TextBlock Text="${res:Translator.Terms.Avoided}" TextWrapping="Wrap" />
			    <TextBox x:Name="TermAvoidedBox" Margin="0,0,0,4" Text="{Binding SelectedTerm.Avoided}" IsReadOnly="{Binding SelectedTerm.IsReadOnly, Mode=OneWay}" />
			    <TextBlock Text="${res:Translator.Terms.Definition}" />
			    <TextBox x:Name="TermDefinitionBox" Margin="0,0,0,4" TextWrapping="Wrap" MinLines="2" Text="{Binding SelectedTerm.Definition}" IsReadOnly="{Binding SelectedTerm.IsReadOnly, Mode=OneWay}" />
			  </StackPanel>
			  <TextBlock x:Name="TermText" DockPanel.Dock="Bottom" Margin="0,4,8,0" TextWrapping="Wrap" Text="{Binding TermMessage}" />
			  <DataGrid x:Name="TermsGrid" AutoGenerateColumns="False" CanUserAddRows="False" CanUserDeleteRows="False" IsReadOnly="True" SelectionMode="Single" SelectionUnit="FullRow"
			            HeadersVisibility="Column" GridLinesVisibility="Horizontal" HorizontalGridLinesBrush="{DynamicResource Border}" ItemsSource="{Binding Terms}" SelectedItem="{Binding SelectedTerm}">
			    <DataGrid.Columns>
			      <DataGridTextColumn Header="${res:Translator.Terms.Term}" Width="*" MinWidth="80" Binding="{Binding Source, Mode=OneWay}" />
			      <DataGridTextColumn Header="${res:Translator.Translation}" Width="*" MinWidth="80" Binding="{Binding Preferred, Mode=OneWay}" />
			      <DataGridTextColumn Header="${res:Translator.Entries}" Width="Auto" MinWidth="44" SortMemberPath="Count" Binding="{Binding Uses, Mode=OneWay}" />
			      <DataGridTextColumn Header="${res:Translator.Terms.Wrong}" Width="Auto" MinWidth="44" SortMemberPath="WrongCount" Binding="{Binding Wrong, Mode=OneWay}" />
			    </DataGrid.Columns>
			  </DataGrid>
			</DockPanel>
			""");
}

/// <summary>The progress of a translation project by language and by file. Opening a language shows its <see cref="TranslationProjectView"/>.</summary>
public sealed class TranslationOverviewView : AbstractViewContent
{
	FrameworkElement? root;

	public TranslationOverviewView(TranslationWorkspace workspace)
	{
		Model = new TranslationOverviewModel();
		TitleName = workspace.Name;
		InfoTip = workspace.ProjectFile;
		Model.Show(workspace);
	}

	public TranslationOverviewModel Model { get; }
	public override bool CloseWithSolution => true;
	public override object Control {
		get {
			if (root == null) {
				root = (FrameworkElement)XamlReader.Parse(TranslatorEditor.Localize(Xaml));
				root.DataContext = Model;
			}
			return root;
		}
	}

	const string Xaml = """
		<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
		      xmlns:core="http://icsharpcode.net/sharpdevelop/core" Margin="8">
		  <Grid.Resources>
		    <Style x:Key="IconButton" TargetType="{x:Type ButtonBase}">
		      <Setter Property="Padding" Value="3" />
		      <Setter Property="Background" Value="Transparent" />
		      <Setter Property="BorderBrush" Value="Transparent" />
		      <Setter Property="VerticalAlignment" Value="Center" />
		      <Setter Property="AutomationProperties.Name" Value="{Binding ToolTip, RelativeSource={RelativeSource Self}}" />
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
		  </Grid.Resources>
		  <Grid.RowDefinitions>
		    <RowDefinition Height="Auto" />
		    <RowDefinition Height="*" />
		    <RowDefinition Height="Auto" />
		    <RowDefinition Height="*" />
		  </Grid.RowDefinitions>
		  <DockPanel Margin="0,0,0,4">
		    <Button x:Name="RefreshButton" DockPanel.Dock="Right" Style="{StaticResource IconButton}" ToolTip="${res:Translator.Refresh}" Command="{Binding Refresh}">
		      <Image Source="{core:GetBitmap Icons.16x16.Refresh}" Width="16" Height="16" />
		    </Button>
		    <TextBlock Text="${res:Translator.Languages}" FontWeight="Bold" VerticalAlignment="Center" />
		  </DockPanel>
		  <DataGrid x:Name="LanguagesGrid" Grid.Row="1" AutoGenerateColumns="False" CanUserAddRows="False" CanUserDeleteRows="False" IsReadOnly="True"
		            SelectionUnit="FullRow" HeadersVisibility="Column" GridLinesVisibility="Horizontal" HorizontalGridLinesBrush="{DynamicResource Border}" ItemsSource="{Binding Languages}">
		    <DataGrid.Columns>
		      <DataGridTextColumn Header="${res:Translator.Language}" Width="*" MinWidth="170" Binding="{Binding Progress.DisplayName, Mode=OneWay}" />
		      <DataGridTemplateColumn Width="40" MinWidth="40">
		        <DataGridTemplateColumn.CellTemplate>
		          <DataTemplate><Button Style="{StaticResource IconButton}" Margin="4,2,4,2" HorizontalAlignment="Center" ToolTip="${res:Translator.Open}" Command="{Binding Open}"><Image Source="{core:GetBitmap Icons.16x16.OpenFile}" Width="16" Height="16" /></Button></DataTemplate>
		        </DataGridTemplateColumn.CellTemplate>
		      </DataGridTemplateColumn>
		      <DataGridTextColumn Header="${res:Translator.Progress}" Width="80" MinWidth="80" Binding="{Binding Progress.Percent, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Translated}" Width="100" MinWidth="100" Binding="{Binding Progress.Translated, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Review.Done}" Width="100" MinWidth="100" Binding="{Binding Progress.Reviewed, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Untranslated}" Width="100" MinWidth="100" Binding="{Binding Progress.Untranslated, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Fuzzy}" Width="100" MinWidth="100" Binding="{Binding Progress.Fuzzy, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Problems}" Width="100" MinWidth="100" Binding="{Binding Progress.Problems, Mode=OneWay}" />
		      <DataGridTextColumn Width="*" MinWidth="60" Binding="{Binding Progress.Error, Mode=OneWay}" />
		    </DataGrid.Columns>
		  </DataGrid>
		  <TextBlock Grid.Row="2" Text="${res:Translator.Files}" FontWeight="Bold" Margin="0,10,0,4" />
		  <DataGrid x:Name="SourcesGrid" Grid.Row="3" AutoGenerateColumns="False" CanUserAddRows="False" CanUserDeleteRows="False" IsReadOnly="True"
		            SelectionUnit="FullRow" HeadersVisibility="Column" GridLinesVisibility="Horizontal" HorizontalGridLinesBrush="{DynamicResource Border}" ItemsSource="{Binding Sources}">
		    <DataGrid.Columns>
		      <DataGridTextColumn Header="${res:Translator.File}" Width="*" MinWidth="170" Binding="{Binding Name, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Entries}" Width="80" MinWidth="80" Binding="{Binding Entries, Mode=OneWay}" />
		      <DataGridTextColumn Header="${res:Translator.Progress}" Width="80" MinWidth="80" SortMemberPath="Percent" Binding="{Binding Percent, Mode=OneWay, StringFormat={}{0}%}" />
		      <DataGridTextColumn Header="${res:Translator.Incomplete}" Width="2*" MinWidth="120" Binding="{Binding Incomplete, Mode=OneWay}" />
		      <DataGridTextColumn Width="*" MinWidth="60" Binding="{Binding Error, Mode=OneWay}" />
		    </DataGrid.Columns>
		  </DataGrid>
		</Grid>
		""";
}

public sealed class TranslationOverviewModel : NotifyPropertyChangedObject
{
	int loads;

	public TranslationOverviewModel() => Refresh = new AsyncCommand((_, _) => {
		Show(Workspace);
		return Task.CompletedTask;
	});

	public TranslationWorkspace Workspace { get; private set; } = null!;
	public ObservableCollection<LanguageRow> Languages { get; } = new();
	public ObservableCollection<SourceProgress> Sources { get; } = new();
	public AsyncCommand Refresh { get; }
	/// <summary>Ends when the progress is shown.</summary>
	internal Task Loading { get; private set; } = Task.CompletedTask;

	internal void Show(TranslationWorkspace workspace)
	{
		Workspace = workspace;
		Loading = LoadAsync(workspace, ++loads);
	}

	async Task LoadAsync(TranslationWorkspace workspace, int load)
	{
		var (languages, sources) = await Task.Run(() => workspace.Progress());
		SD.MainThread.InvokeIfRequired(() => {
			if (load != loads) return;
			Languages.Clear();
			foreach (var language in languages) Languages.Add(new LanguageRow(language, l => TranslationProjects.ShowLanguage(workspace, l.Language)));
			Sources.Clear();
			foreach (var source in sources) Sources.Add(source);
		});
	}
}
