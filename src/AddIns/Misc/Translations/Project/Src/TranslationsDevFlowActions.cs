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

	[DevFlowAction("od.translator.status", Description = "Inspect the active translator view: language, progress, filter and the listed rows")]
	public static string TranslatorStatus()
	{
		var view = Translator();
		if (view == null) return JsonSerializer.Serialize(new { active = false });
		var model = view.Model;
		return JsonSerializer.Serialize(new {
			active = true, language = model.Language, dirty = model.IsDirty, filter = model.Filter.ToString(), search = model.Search,
			total = model.Total, translated = model.TranslatedCount, fuzzy = model.FuzzyCount, untranslated = model.UntranslatedCount,
			obsolete = model.ObsoleteCount, problems = model.ProblemCount, glossaryTerms = model.Glossary.Terms.Count, summary = view.EditorModel.Summary, error = view.EditorModel.Error, percent = model.PercentComplete, listedRows = view.ListedRowCount, columns = view.ColumnHeaders,
			rows = model.VisibleRows.Select(r => new { source = r.Source, context = r.Context, translation = r.Translation, state = r.State.ToString(), fuzzy = r.IsFuzzy, comment = r.TranslatorComment, readOnly = r.IsReadOnly, accepted = r.IsAccepted, problems = r.Problems.Select(p => p.Detail.Length == 0 ? p.Kind.ToString() : p.Kind + " " + p.Detail) })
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

	[DevFlowAction("od.translator.confirm-listed", Description = "Confirm every listed translation of a culture .resx for the source as it is now")]
	public static string ConfirmListed()
	{
		var view = Translator();
		return JsonSerializer.Serialize(new { success = view?.Model.Reviews != null, confirmed = view?.Model.ConfirmListed() ?? 0 });
	}

	[DevFlowAction("od.translator.open-glossary", Description = "Open the glossary of the active translator view's culture .resx in the editor, creating it the first time")]
	public static string OpenGlossary()
	{
		var view = Translator();
		if (view is not { Model.ComparesEntries: true }) return JsonSerializer.Serialize(new { success = false });
		view.EditorModel.OpenGlossaryFile();
		return JsonSerializer.Serialize(new { success = view.EditorModel.Error.Length == 0, path = view.EditorModel.FilePath + TranslationGlossary.FileExtension });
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
