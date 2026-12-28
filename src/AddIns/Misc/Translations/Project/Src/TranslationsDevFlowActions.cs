using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Workbench;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.Translations;

[DevFlowUIThread]
public static class TranslationsDevFlowActions
{
	[DevFlowAction("od.translations.update", Description = "Regenerate a project's po/<project>.pot from its translatable sources and merge every po/*.po; the project is the one whose file is given, else the solution's first project")]
	public static async Task<string> Update(string projectFile = "")
	{
		var project = await TranslationsService.FindProjectAsync(projectFile, CancellationToken.None);
		var result = TranslationsService.Update(project);
		return JsonSerializer.Serialize(new {
			success = result != null,
			potPath = result?.PotPath, stringCount = result?.StringCount ?? 0, potWritten = result?.PotWritten ?? false,
			updatedCatalogs = result?.UpdatedCatalogs ?? System.Array.Empty<string>()
		});
	}

	/// <summary>The open translator (its model and grid), brought forward: the active window's Translator tab, else the first open one.</summary>
	sealed record TranslatorView(TranslatorEditorModel EditorModel, DataGrid Grid)
	{
		public TranslatorModel Model => EditorModel.Model;
		public int ListedRowCount { get { Grid.UpdateLayout(); return Grid.Items.Count; } }
		public IReadOnlyList<string> ColumnHeaders => Grid.Columns.Where(c => c.Visibility == Visibility.Visible).Select(c => c.Header as string ?? "").ToList();
	}

	static TranslatorView? Translator()
	{
		// A translation project's language is a translator too.
		if (SD.Workbench.ActiveViewContent is TranslationProjectView projectView) return OfProject(projectView);
		IWorkbenchWindow? window = SD.Workbench.ActiveViewContent?.WorkbenchWindow;
		ExtensionEditorView? view = window?.ViewContents.OfType<ExtensionEditorView>().FirstOrDefault(IsTranslator)
			?? SD.Workbench.ViewContentCollection.SelectMany(v => v.WorkbenchWindow?.ViewContents ?? (IList<IViewContent>)Array.Empty<IViewContent>())
				.OfType<ExtensionEditorView>().FirstOrDefault(IsTranslator);
		if (view?.WorkbenchWindow is not { } viewWindow)
			return null;
		viewWindow.SelectWindow();
		viewWindow.SwitchView(viewWindow.ViewContents.IndexOf(view));
		// The content is created asynchronously the first time the tab is shown: let the dispatcher run until it is there.
		var deadline = DateTime.UtcNow.AddSeconds(10);
		while ((view.Content.Root?.DataContext is not TranslatorEditorModel || view.Content.Root.FindName("TranslatorGrid") is not DataGrid) && DateTime.UtcNow < deadline) {
			var frame = new DispatcherFrame();
			Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
			Dispatcher.PushFrame(frame);
		}
		return view.Content.Root is { DataContext: TranslatorEditorModel model } root && root.FindName("TranslatorGrid") is DataGrid grid
			? new TranslatorView(model, grid) : null;
	}

	static TranslatorView OfProject(TranslationProjectView view)
	{
		view.Rebuild(); // when it is still to come
		return new TranslatorView(view.Model, (DataGrid)view.Root.FindName("TranslatorGrid"));
	}

	static bool IsTranslator(ExtensionEditorView view) => view.Content.ToolWindowType == typeof(TranslatorEditor);

	[DevFlowAction("od.translator.status", Description = "Inspect the active translator view: language, progress, filter and the listed rows, all of them or limit rows from offset")]
	public static string TranslatorStatus(int offset = 0, int limit = int.MaxValue)
	{
		var view = Translator();
		if (view == null) return JsonSerializer.Serialize(new { active = false });
		var model = view.Model;
		return JsonSerializer.Serialize(new {
			active = true, language = model.Language, dirty = model.IsDirty, filter = model.Filter.ToString(), search = model.Search,
			total = model.Total, translated = model.TranslatedCount, fuzzy = model.FuzzyCount, untranslated = model.UntranslatedCount,
			obsolete = model.ObsoleteCount, problems = model.ProblemCount, glossaryTerms = model.Glossary.Terms.Count, summary = view.EditorModel.Summary, error = view.EditorModel.Error, percent = model.PercentComplete, listedRows = view.ListedRowCount, columns = view.ColumnHeaders,
			rowCount = model.VisibleRows.Count,
			rows = model.VisibleRows.Skip(offset).Take(limit).Select(r => new { source = r.Source, context = r.Context, translation = r.Translation, reference = r.Reference, state = r.State.ToString(), fuzzy = r.IsFuzzy, comment = r.TranslatorComment, readOnly = r.IsReadOnly, accepted = r.IsAccepted, origin = r.OriginText, review = r.ReviewText, notes = r.Notes, problems = r.Problems.Select(p => p.Detail.Length == 0 ? p.Kind.ToString() : p.Kind + " " + p.Detail) })
		});
	}

	[DevFlowAction("od.translator.set-translation", Description = "Set the translation of the entry with this msgid (and context, when given) in the active translator view, as typing into its cell does")]
	public static string SetTranslation(string msgId, string translation, string context = "")
	{
		var view = Translator();
		var row = view?.Model.Find(msgId, context.Length == 0 ? null : context);
		if (row == null) return JsonSerializer.Serialize(new { success = false });
		row.Translation = translation;
		return JsonSerializer.Serialize(new { success = !row.IsReadOnly, state = row.State.ToString(), dirty = view!.Model.IsDirty });
	}

	sealed record NewTranslation(string Context, string Translation, string? Source = null);

	[DevFlowAction("od.translator.set-translations", Description = "Set many translations at once in the active translator view, from a JSON array of { context, translation, source }, where source may be left out for a .resx. Nothing is set when an entry is missing")]
	public static string SetTranslations(string translations)
	{
		var view = Translator();
		List<NewTranslation>? items;
		try { items = JsonSerializer.Deserialize<List<NewTranslation>>(translations, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
		catch (JsonException ex) { return JsonSerializer.Serialize(new { success = false, error = ex.Message }); }
		if (view == null || items == null) return JsonSerializer.Serialize(new { success = false });
		var rows = view.Model.AllRows.Where(r => !r.IsReadOnly).ToLookup(r => r.Context);
		var found = items.ConvertAll(i => rows[i.Context ?? ""].FirstOrDefault(r => i.Source == null ? i.Context?.Length > 0 : r.Source == i.Source));
		var missing = items.Where((item, index) => found[index] == null || item.Translation == null).Select(i => i.Context ?? i.Source).ToList();
		if (missing.Count > 0) return JsonSerializer.Serialize(new { success = false, missing });
		view.Model.Edit(() => { for (int i = 0; i < items.Count; i++) found[i]!.Translation = items[i].Translation; });
		return JsonSerializer.Serialize(new { success = true, count = items.Count, dirty = view.Model.IsDirty });
	}

	[DevFlowAction("od.translator.replace", Description = "Preview replacing a text in the listed translations of the active translator view; with apply, replace the ones that add no problem")]
	public static string Replace(string find, string replacement, bool matchCase = true, bool apply = false)
	{
		var view = Translator();
		if (view == null) return JsonSerializer.Serialize(new { success = false });
		var editor = view.EditorModel;
		editor.IsReplacing = true;
		(editor.Find, editor.ReplaceWith, editor.MatchCase) = (find, replacement, matchCase);
		editor.Preview();
		var rows = editor.Model.Replacements!.Select(r => new { context = r.Context, source = r.Source, translation = r.Translation, replacement = r.Replacement, selected = r.IsReplacementSelected, problems = r.ReplacementProblems }).ToList();
		string message = editor.ReplaceMessage;
		var columns = view.ColumnHeaders;
		return JsonSerializer.Serialize(new { success = true, message, listedRows = view.ListedRowCount, columns, rows, replaced = apply ? editor.Apply() : 0 });
	}

	[DevFlowAction("od.translator.translate", Description = "Plan translating the listed untranslated entries of the active translator view with the Chat add-in's agent; with run, do it, as the Translate button does after its question")]
	public static async Task<string> Translate(bool run = false)
	{
		var view = Translator();
		if (view == null) return JsonSerializer.Serialize(new { success = false });
		var editor = view.EditorModel;
		object? planned = null;
		bool available = editor.TranslateVisibility == "Visible";
		if (available)
			await editor.TranslateListedAsync((plan, agent, language) => {
				planned = new { agent = agent.Name, model = agent.Model, language, entries = plan.EntryCount, copied = plan.CopiedCount, texts = plan.TextCount, requests = plan.RequestCount, estimatedTokens = plan.EstimatedTokens };
				return Task.FromResult(run);
			});
		return JsonSerializer.Serialize(new { success = available && editor.Error.Length == 0, available, planned, message = editor.TranslateMessage, error = editor.Error });
	}

	[DevFlowAction("od.translator.set-fuzzy", Description = "Mark or unmark the entry with this msgid as fuzzy in the active translator view")]
	public static string SetFuzzy(string msgId, bool fuzzy, string context = "")
	{
		var view = Translator();
		var row = view?.Model.Find(msgId, context.Length == 0 ? null : context);
		if (row == null) return JsonSerializer.Serialize(new { success = false });
		row.IsFuzzy = fuzzy;
		return JsonSerializer.Serialize(new { success = !row.IsReadOnly, state = row.State.ToString() });
	}

	[DevFlowAction("od.translator.set-accepted", Description = "Accept the translation of the entry with this msgid as it is, whatever the checks say, or take that back")]
	public static string SetAccepted(string msgId, bool accepted, string context = "")
	{
		var row = Translator()?.Model.Find(msgId, context.Length == 0 ? null : context);
		if (row == null) return JsonSerializer.Serialize(new { success = false });
		row.IsAccepted = accepted;
		return JsonSerializer.Serialize(new { success = row.IsAccepted == accepted, state = row.State.ToString() });
	}

	[DevFlowAction("od.translator.confirm-listed", Description = "Confirm every listed translation of a culture .resx or string-resources.json for the source as it is now")]
	public static string ConfirmListed()
	{
		var view = Translator();
		return JsonSerializer.Serialize(new { success = view?.Model.Reviews != null, confirmed = view?.Model.ConfirmListed() ?? 0 });
	}

	[DevFlowAction("od.translator.open-glossary", Description = "Open the glossary of the active translator view's culture .resx or string-resources.json in the editor, creating it the first time")]
	public static string OpenGlossary()
	{
		var view = Translator();
		if (view is not { Model.ComparesEntries: true }) return JsonSerializer.Serialize(new { success = false });
		view.EditorModel.OpenGlossaryFile();
		return JsonSerializer.Serialize(new { success = view.EditorModel.Error.Length == 0, path = view.EditorModel.FilePath + TranslationGlossary.FileExtension });
	}

	[DevFlowAction("od.translator.languages", Description = "List all languages of the active translator view's file with their progress, as its All languages button does")]
	public static async Task<string> Languages()
	{
		var view = Translator();
		if (view == null) return JsonSerializer.Serialize(new { success = false });
		var editor = view.EditorModel;
		editor.ShowsLanguages = true;
		await editor.LoadLanguagesAsync();
		var languages = editor.Languages.Select(l => l.Progress).ToList();
		var rowsShown = view.Grid.Visibility == Visibility.Visible;
		editor.ShowsLanguages = false;
		return JsonSerializer.Serialize(new { success = true, rowsShown, languages });
	}

	[DevFlowAction("od.translator.open-language", Description = "Open another language of the active translator view's file in its translator, as the Open button in the list of languages does")]
	public static string OpenLanguage(string language)
	{
		var path = Translator() is { } view ? TranslationLanguages.FilesOf(view.EditorModel.FilePath).FirstOrDefault(f => TranslationLanguages.LanguageOf(f) == language) : null;
		if (path != null) TranslatorEditorModel.ShowTranslator(path);
		return JsonSerializer.Serialize(new { success = path != null, path });
	}

	[DevFlowAction("od.translator.reference", Description = "Show another language's translations beside the source in the active translator view; an empty language shows none")]
	public static string Reference(string language = "")
	{
		var editor = Translator()?.EditorModel;
		int index = editor == null ? -1 : language.Length == 0 ? 0 : Array.IndexOf(editor.ReferenceNames, language, 1);
		if (index < 0) return JsonSerializer.Serialize(new { success = false });
		editor!.ReferenceIndex = index;
		return JsonSerializer.Serialize(new { success = true });
	}

	[DevFlowAction("od.translator.filter", Description = "Show a filter (All, NeedsWork, Untranslated, Fuzzy, Translated, Obsolete, Problems, SameAsSource, or one kind of problem such as MissingAccessKey) and a search text in the active translator view")]
	public static string Filter(string filter, string search = "")
	{
		var view = Translator();
		TranslationProblemKind? kind = System.Enum.TryParse<TranslationProblemKind>(filter, true, out var parsed) ? parsed : null;
		var shown = TranslationFilter.Problems;
		if (view == null || kind == null && !System.Enum.TryParse(filter, true, out shown)) return JsonSerializer.Serialize(new { success = false });
		view.EditorModel.Show(shown, search, kind);
		return JsonSerializer.Serialize(new { success = true, rows = view.Model.VisibleRows.Count });
	}

	[DevFlowAction("od.translation-project.overview", Description = "Show the languages and files of a translation project (.transproj) with their progress, as Translate in its menu does; without a path the solution's first one")]
	public static async Task<string> ProjectOverview(string projectFile = "")
	{
		if (TranslationProjects.Find(projectFile) is not { } project || TranslationProjects.ShowOverview(project) is not { } view) return JsonSerializer.Serialize(new { success = false });
		await view.Model.Loading;
		return JsonSerializer.Serialize(new { success = true, termbase = view.Model.Workspace.TermbasePath, languages = view.Model.Languages.Select(l => l.Progress), sources = view.Model.Sources });
	}

	[DevFlowAction("od.translation-project.open", Description = "Open a language of a translation project; the od.translator actions then work on all its files")]
	public static string OpenProjectLanguage(string language, string projectFile = "")
	{
		if (TranslationProjects.Find(projectFile) is not { } project) return JsonSerializer.Serialize(new { success = false });
		TranslationProjects.ShowLanguage(TranslationProjects.WorkspaceOf(project), language);
		return ProjectStatus();
	}

	static ProjectTranslatorModel? ProjectModel() => SD.Workbench.ActiveViewContent is TranslationProjectView view ? (ProjectTranslatorModel)OfProject(view).EditorModel : null;

	[DevFlowAction("od.translation-project.status", Description = "Inspect the active language of a translation project: its files, the unsaved ones, the terms listed and all terms with the entries that use them")]
	public static string ProjectStatus()
	{
		if (ProjectModel() is not { } model) return JsonSerializer.Serialize(new { success = false });
		var view = (TranslationProjectView)SD.Workbench.ActiveViewContent;
		return JsonSerializer.Serialize(new {
			success = true, language = view.Language, summary = model.Summary, error = model.Error, message = model.TermMessage, listedRows = model.Rows.Count,
			files = model.Model.Files.Select(f => f.Name), unsaved = ((IViewContent)view).Files.Where(f => f.IsDirty).Select(f => f.FileName.ToString()),
			selectedTerm = model.SelectedTerm?.Source, listedTerms = model.Terms.Select(t => t.Source),
			terms = model.AllTerms.Select(t => new { term = t.Source, preferred = t.Preferred, admitted = t.Admitted, forms = t.Forms, avoided = t.Avoided, definition = t.Definition, entries = t.Count, wrong = t.WrongCount, origin = t.Origin })
		});
	}

	[DevFlowAction("od.translation-project.select", Description = "Choose a file ('' for all), hide the reviewed entries or not, list only the texts to start with or not, and select an entry by its name in the active language of a translation project, which lists the entry's terms")]
	public static string SelectEntry(string file = "", string context = "", bool hideReviewed = false, bool startHere = false)
	{
		if (ProjectModel() is not { } model) return JsonSerializer.Serialize(new { success = false });
		var index = file.Length == 0 ? 0 : Array.IndexOf(model.FileNames, file, 1);
		if (index >= 0) model.FileIndex = index;
		(model.HidesReviewed, model.StartsHere) = (hideReviewed, startHere);
		var row = context.Length == 0 ? null : model.Rows.FirstOrDefault(r => r.Context == context);
		model.SelectedRow = row;
		return JsonSerializer.Serialize(new { success = index >= 0 && (row != null || context.Length == 0), rows = model.Rows.Count, translation = row?.Translation, terms = model.Terms.Select(t => t.Source) });
	}

	[DevFlowAction("od.translation-project.related", Description = "The related entries and the places of the selected entry of the active language of a translation project, as the part below its list shows them. goTo selects the related entry of that name, back returns to the entry before, diagram draws them or lists them; the answer is then for the new entry")]
	public static async Task<string> RelatedEntriesOf(string goTo = "", bool back = false, bool diagram = true)
	{
		if (ProjectModel() is not { SelectedRow: not null } model) return JsonSerializer.Serialize(new { success = false });
		model.ShowsDiagram = diagram;
		model.ListRelated();
		if (goTo.Length > 0) {
			if (model.Related.FirstOrDefault(r => r.Row.Context == goTo) is not { } related) return JsonSerializer.Serialize(new { success = false });
			model.GoTo(related.Row);
		}
		if (back) model.Back();
		model.ListRelated();
		await model.PlacesFound;
		model.ListRelated();
		return JsonSerializer.Serialize(new { success = true, entry = model.SelectedRow?.Context, listedRows = model.Rows.Count, shown = model.ShowsRelated, message = model.PlacesMessage,
			places = model.Places.Select(p => new { text = p.Text, source = p.Source }),
			menu = model.MenuOfEntry?.Entries.Select(e => e.Label.Length == 0 ? "-" : model.RowOf(e.Name)?.Translation ?? e.Label),
			related = model.Related.Select(r => new { relation = r.Relation, file = r.Row.File.Name, context = r.Row.Context, source = r.Row.Source, translation = r.Row.Translation, review = r.Row.ReviewText }) });
	}

	[DevFlowAction("od.translation-project.next", Description = "Go on to the next entry with something to do in the active language of a translation project, as the buttons and Ctrl+Enter do; mark marks the selected one as reviewed before, use takes over the translation of the related entry of that name and stays")]
	public static string NextEntry(bool mark = false, string use = "")
	{
		if (ProjectModel() is not { } model) return JsonSerializer.Serialize(new { success = false });
		if (use.Length > 0) {
			model.ListRelated();
			if (model.Related.FirstOrDefault(r => r.Row.Context == use) is not { } related) return JsonSerializer.Serialize(new { success = false });
			model.Use(related.Row);
		} else if (mark) model.MarkAndGoOn();
		else model.GoOn();
		return JsonSerializer.Serialize(new { success = true, entry = model.SelectedRow?.Context, translation = model.SelectedRow?.Translation, review = model.SelectedRow?.ReviewText, note = model.NoteText, link = model.NoteLink, summary = model.Summary });
	}

	[DevFlowAction("od.translation-project.term", Description = "Add or select a term in the active language of a translation project and set its parts, several words separated with '|'; null leaves one as it is. Another preferred translation previews the replacements. entries lists only the entries with the term, remove removes it")]
	public static string EditTerm(string term, string? preferred = null, string? admitted = null, string? forms = null, string? avoided = null, string? definition = null, bool entries = false, bool remove = false)
	{
		if (ProjectModel() is not { } model || model.Add(term) is not { } row) return JsonSerializer.Serialize(new { success = false });
		if (admitted != null) row.Admitted = admitted;
		if (forms != null) row.Forms = forms;
		if (avoided != null) row.Avoided = avoided;
		if (definition != null) row.Definition = definition;
		if (preferred != null) row.Preferred = preferred;
		if (entries || model.Model.Replacements == null) model.ShowsTermEntries = entries;
		if (remove) model.Remove(row);
		return JsonSerializer.Serialize(new { success = true, entries = row.Count, wrong = row.WrongCount, listedRows = model.Rows.Count, message = model.ReplaceMessage,
			replacements = model.Model.Replacements?.Select(r => new { file = r.File.Name, context = r.Context, translation = r.Translation, replacement = r.Replacement, selected = r.IsReplacementSelected }) });
	}

	[DevFlowAction("od.translation-project.import-terms", Description = "Import the terms of a TBX file that the entries use, as the Import button does")]
	public static string ImportTerms(string path)
	{
		var model = ProjectModel();
		return JsonSerializer.Serialize(new { success = model != null, count = model?.Import(path) ?? 0, message = model?.TermMessage });
	}

	[DevFlowAction("od.translation-project.synchronize", Description = "Bring the XLIFF files of all languages of a translation project up to date with the program's files, as Update Translation Files does; writeProgramFiles also writes what was translated in the XLIFF files, as Write Program Files does. tool names what made the translations that the XLIFF files have not seen; without it their origin is unknown")]
	public static async Task<string> Synchronize(string projectFile = "", bool writeProgramFiles = false, string tool = "")
	{
		if (TranslationProjects.Find(projectFile) is not { } project || TranslationProjects.WorkspaceOf(project).XliffFolder == null) return JsonSerializer.Serialize(new { success = false });
		var (changes, written, message) = await TranslationProjects.SynchronizeAsync(project, writeProgramFiles, tool.Length == 0 ? null : new TranslationOrigin(Tool: tool));
		return JsonSerializer.Serialize(new { success = true, added = changes.Added, changed = changes.Changed, removed = changes.Removed, toCheck = changes.ToCheck, taken = changes.Taken, written, message });
	}

	[DevFlowAction("od.translation-project.mark-reviewed", Description = "Mark the selected entry of the active language of a translation project as reviewed, as the button does; name sets Your name before")]
	public static string MarkReviewed(string name = "")
	{
		if (ProjectModel() is not { SelectedRow: { } row } model) return JsonSerializer.Serialize(new { success = false });
		if (name.Length > 0) model.UserName = name;
		row.MarkReviewed();
		return JsonSerializer.Serialize(new { success = row.Level == ReviewLevel.Done, review = row.ReviewText, state = row.State.ToString() });
	}
}
