using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Lets the coding agents in the Chat window read the Error List, the documents as the editors hold them, and the open
	/// solution. A Keystone Shell product has the document tools when it has the editor, and never the others.
	/// </summary>
	public sealed class ShellChatTools : IChatToolSource
	{
		[Contribution]
		public static BrokeredServiceConfiguration Configuration { get; } =
			new(ChatToolService.Name, ChatToolService.Version, typeof(IChatToolSource), typeof(ShellChatTools));

		const int MaxTasks = 200;
		const int MaxLines = 400;
		const int MaxSelection = 20000;

		const string LinesArguments = """{"type":"object","properties":{"first_line":{"type":"integer","description":"The first line to read, from 1. By default the part around the caret."},"last_line":{"type":"integer","description":"The last line to read; at most 400 lines are returned."}}}""";

		static bool HasEditor => ShellProduct.Current == null || ShellProduct.Current.HasPart("editor");

		static Task<T> OnMainThread<T>(Func<T> read, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(read, DispatcherPriority.Normal, cancellationToken);

		public Task<string> GetInstructionsAsync(CancellationToken cancellationToken)
			=> HasEditor ? OnMainThread(Describe, cancellationToken) : Task.FromResult<string>(null);

		static string Describe()
		{
			var text = new StringBuilder();
			if (ShellProduct.SupportsProjects) {
				if (SD.ProjectService.CurrentSolution is { } solution)
					text.Append("The open solution is '").Append(solution.FileName).Append("'. ");
				int errors = TaskService.GetCount(TaskType.Error);
				if (errors > 0)
					text.Append("The Error List shows ").Append(errors).Append(errors == 1 ? " error" : " errors").Append(" ('error_list' has them). ");
			}
			if (SD.GetActiveViewContentService<ITextEditor>() is { FileName: not null } editor) {
				text.Append("The document the user looks at is '").Append(editor.FileName).Append("', with the caret on line ").Append(editor.Caret.Line);
				if (editor.SelectionLength > 0)
					text.Append(" and lines ").Append(LineOf(editor, editor.SelectionStart)).Append(" to ").Append(LineOf(editor, editor.SelectionStart + editor.SelectionLength)).Append(" selected");
				text.Append(": \"this file\", \"here\" and \"the selection\" mean that. 'active_document' has its text with the changes not saved yet.");
			}
			return text.Length == 0 ? null : text.ToString().TrimEnd();
		}

		static int LineOf(ITextEditor editor, int offset) => editor.Document.GetLocation(Math.Min(offset, editor.Document.TextLength)).Line;

		public Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken)
		{
			var tools = new List<ChatTool>();
			if (HasEditor) {
				tools.Add(new ChatTool("active_document", "The document the user looks at: its path, caret, selected text, and text as the editor holds it, with unsaved changes.", LinesArguments));
				tools.Add(new ChatTool("open_documents", "The documents open in the IDE, with which one is active and which have unsaved changes (the files on disk are older then).", ChatToolService.NoArguments));
			}
			if (ShellProduct.SupportsProjects) {
				tools.Add(new ChatTool("error_list", "The IDE's Error List: errors, warnings and messages of the last build and of live analysis, and failed tests, with file and line. It is what the IDE knows now; it starts no build.", ChatToolService.NoArguments));
				tools.Add(new ChatTool("solution_info", "The open solution: its projects, startup project and active configuration.", ChatToolService.NoArguments));
			}
			return Task.FromResult<IReadOnlyList<ChatTool>>(tools);
		}

		public async Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken)
		{
			switch (name) {
				case "active_document" when HasEditor:
					int? first, last;
					try {
						using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
						first = ChatToolService.Number(document.RootElement, "first_line");
						last = ChatToolService.Number(document.RootElement, "last_line");
					} catch (JsonException ex) {
						return ChatToolService.Error(ex.Message);
					}
					return await OnMainThread(() => ActiveDocument(first, last), cancellationToken).ConfigureAwait(false);
				case "open_documents" when HasEditor:
					return await OnMainThread(OpenDocuments, cancellationToken).ConfigureAwait(false);
				case "error_list" when ShellProduct.SupportsProjects:
					return await OnMainThread(ErrorList, cancellationToken).ConfigureAwait(false);
				case "solution_info" when ShellProduct.SupportsProjects:
					return await OnMainThread(SolutionInfo, cancellationToken).ConfigureAwait(false);
				default:
					return ChatToolService.Unknown(name);
			}
		}

		static ChatToolResult ActiveDocument(int? first, int? last)
		{
			if (SD.GetActiveViewContentService<ITextEditor>() is not { } editor)
				return ChatToolService.Error("No text document is active.");
			var document = editor.Document;
			var (from, to) = Lines(document.LineCount, editor.Caret.Line, first, last);
			int start = document.GetLineByNumber(from).Offset;
			string selection = editor.SelectionLength > 0 ? editor.SelectedText : null;
			return ChatToolService.Json(new {
				path = editor.FileName?.ToString(),
				unsavedChanges = SD.Workbench.ActiveViewContent?.IsDirty == true,
				caretLine = editor.Caret.Line,
				caretColumn = editor.Caret.Column,
				selection = selection?.Length > MaxSelection ? selection.Substring(0, MaxSelection) : selection,
				selectionIsCut = selection?.Length > MaxSelection ? true : (bool?)null,
				lineCount = document.LineCount,
				firstLine = from,
				lastLine = to,
				text = document.GetText(start, document.GetLineByNumber(to).EndOffset - start),
			});
		}

		/// <summary>
		/// The lines to answer with: those asked for, else the part around the caret, never more than <see cref="MaxLines"/> and
		/// always within the document.
		/// </summary>
		public static (int First, int Last) Lines(int count, int caret, int? first, int? last)
		{
			int from = first ?? (last is { } end ? end - MaxLines + 1 : caret - MaxLines / 2);
			if (first == null)
				from = Math.Min(from, count - MaxLines + 1);
			from = Math.Clamp(from, 1, count);
			int to = Math.Min(last ?? count, from + MaxLines - 1);
			return (from, Math.Clamp(to, from, count));
		}

		static ChatToolResult OpenDocuments()
		{
			var active = SD.Workbench.ActiveViewContent;
			return ChatToolService.Json(SD.Workbench.ViewContentCollection
				.Where(view => view.PrimaryFileName != null)
				.GroupBy(view => view.PrimaryFileName)
				.Select(views => new { path = views.Key.ToString(), active = views.Contains(active), unsavedChanges = views.Any(view => view.IsDirty) })
				.ToArray());
		}

		static ChatToolResult ErrorList()
		{
			var tasks = TaskService.Tasks.Where(task => task.TaskType != TaskType.Comment && !TaskService.IsRepeatedByBuild(task)).ToList();
			return ChatToolService.Json(new {
				errors = tasks.Count(task => task.TaskType == TaskType.Error),
				warnings = tasks.Count(task => task.TaskType == TaskType.Warning),
				messages = tasks.Count(task => task.TaskType == TaskType.Message),
				leftOut = tasks.Count > MaxTasks ? tasks.Count - MaxTasks : (int?)null,
				items = tasks.OrderBy(task => task.TaskType switch { TaskType.Error => 0, TaskType.Warning => 1, _ => 2 }).Take(MaxTasks).Select(task => new {
					type = task.TaskType.ToString(),
					text = task.Description,
					file = task.FileName?.ToString(),
					line = task.Line > 0 ? task.Line : (int?)null,
					column = task.Column > 0 ? task.Column : (int?)null,
					source = task.IsLive ? "live analysis" : "build",
				}).ToArray(),
			});
		}

		static ChatToolResult SolutionInfo()
		{
			if (SD.ProjectService.CurrentSolution is not { } solution)
				return ChatToolService.Error("No solution is open.");
			return ChatToolService.Json(new {
				path = solution.FileName.ToString(),
				configuration = solution.ActiveConfiguration.ToString(),
				startupProject = solution.StartupProject?.Name,
				currentProject = SD.ProjectService.CurrentProject?.Name,
				projects = solution.Projects.Select(project => new { name = project.Name, path = project.FileName.ToString(), language = project.Language }).ToArray(),
			});
		}
	}
}
