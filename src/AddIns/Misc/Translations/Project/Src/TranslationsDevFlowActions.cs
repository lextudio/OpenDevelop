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
			rows = model.VisibleRows.Skip(offset).Take(limit).Select(r => new { source = r.Source, context = r.Context, translation = r.Translation, reference = r.Reference, state = r.State.ToString(), fuzzy = r.IsFuzzy, comment = r.TranslatorComment, readOnly = r.IsReadOnly, accepted = r.IsAccepted, problems = r.Problems.Select(p => p.Detail.Length == 0 ? p.Kind.ToString() : p.Kind + " " + p.Detail) })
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
}
