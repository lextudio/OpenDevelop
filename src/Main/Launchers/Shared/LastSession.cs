#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;

namespace OpenDevelop.Launchers;

/// <summary>What of the last session a start brings back.</summary>
enum SessionPart
{
	/// <summary>Nothing. Copies of unsaved text are put where the user finds them.</summary>
	Nothing,
	/// <summary>All that was open, if some text in it was not saved.</summary>
	WithUnsavedText,
	/// <summary>All that was open.</summary>
	All,
}

/// <summary>
/// Keeps what is open, with copies of the text that is not saved, for the next start: a web page and a tablet end the IDE without asking.
/// On a desktop it keeps only what is not saved: from time to time, and when the session of the user ends (Workbench/UnsavedFiles.cs).
/// All calls are made on the UI thread.
/// </summary>
sealed class LastSession
{
	/// <param name="Copy">The name of the copy of its text, for one that was not saved.</param>
	/// <param name="Before">The hash of the file that was changed, or null if there was none.</param>
	sealed record Document(string File, bool IsUntitled, string? Copy, string? Before, int Caret, bool IsActive);
	/// <param name="Solution">The open solution, project or folder.</param>
	sealed record Session(string? Solution, Document[] Documents);

	sealed class Draft
	{
		public required string Copy { get; init; }
		public string? Before { get; init; }
		public object? Version { get; set; }
		public string? Text { get; set; }
	}

	/// <summary>What was open may be what ended the IDE.</summary>
	const int MostAttempts = 2;
	static readonly TimeSpan longestWait = TimeSpan.FromMinutes(1);

	readonly string folder, index, attempts, unsavedFolder;
	readonly Dictionary<OpenedFile, Draft> drafts = [];
	readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
	readonly DateTime start = DateTime.UtcNow;
	Session? last;
	string written = "";
	int lastCopy;
	bool onlyUnsaved, incomplete;

	/// <summary>On a desktop: what one pass has to write. Only the disk is needed for it, so it can be done on any thread.</summary>
	sealed record Pass(Session Session, List<(Draft Draft, string Text)> Texts);
	List<(Draft Draft, string Text)> texts = [];
	Task<List<Draft>?>? writing;
	bool isInBackground;

	/// <param name="folder">Of this class alone.</param>
	/// <param name="userFolder">Gets a folder with text that could not be brought back.</param>
	public LastSession(string folder, string userFolder, SessionPart part)
	{
		this.folder = folder;
		index = Path.Combine(folder, "session.json");
		attempts = Path.Combine(folder, "attempts");
		unsavedFolder = Path.Combine(userFolder, $"unsaved-{DateTime.Now:yyyyMMdd-HHmmss}");
		last = Read();
		if (last != null && CountAttempt() > MostAttempts)
			part = SessionPart.Nothing;
		if (part == SessionPart.Nothing) {
			foreach (Document document in last?.Documents ?? [])
				PutAside(document);
			last = null;
		} else if (part == SessionPart.WithUnsavedText && last?.Documents.Any(document => document.Copy != null) != true) {
			last = null;
		}
		// The numbers of old copies are not used again before those are brought back.
		lastCopy = last?.Documents.Length ?? 0;
		foreach (Document document in last?.Documents ?? [])
			if (int.TryParse(Path.GetFileNameWithoutExtension(document.Copy), out int number))
				lastCopy = Math.Max(lastCopy, number);
	}

	/// <summary>For the IDE to open first: the solution or the folder. A project file that was open as text would replace it here.</summary>
	public string[] InitialFiles => last?.Solution is { } solution && Path.Exists(solution) ? [solution] : [];

	/// <summary>Whether all that this start brings back is open.</summary>
	public bool IsBack => last == null;

	/// <summary>Once the workbench is shown.</summary>
	public void Start()
	{
		timer.Tick += (_, _) => {
			if (last != null && !IsOpened(last))
				return;
			Restore();
			Write();
			if (File.Exists(attempts))
				Try(() => File.Delete(attempts));
		};
		timer.Start();
		// An IDE that ends in the usual way has asked about unsaved text.
		Application.Current.Exit += (_, _) => {
			timer.Stop();
			Try(() => Directory.Delete(folder, recursive: true));
		};
	}

	/// <summary>The names of the documents that have a copy.</summary>
	public string[] UnsavedDocuments => [.. (last?.Documents ?? []).Where(document => document.Copy != null).Select(document => document.File)];

	/// <summary>
	/// On a desktop: leaves out the documents that were saved after they were copied. The IDE may have ended between the two, and
	/// a question would offer what the file has already.
	/// </summary>
	public void ForgetSaved()
	{
		if (last is { } session)
			last = session with { Documents = [.. session.Documents.Where(document => document.Copy == null || !WasSaved(document))] };
	}

	bool WasSaved(Document document)
	{
		string copy = Path.Combine(folder, document.Copy!);
		if (!File.Exists(copy))
			return true;
		bool same = false;
		Try(() => {
			same = !document.IsUntitled && File.Exists(document.File) && File.ReadAllText(document.File) == File.ReadAllText(copy);
			if (same)
				File.Delete(copy);
		});
		return same;
	}

	/// <summary>On a desktop: opens the copies, without the documents that were saved.</summary>
	public void RestoreUnsaved()
	{
		last = last == null ? null : last with { Documents = [.. last.Documents.Where(document => document.Copy != null)] };
		Restore();
	}

	/// <summary>On a desktop: the copies were not opened, and a later start offers them again.</summary>
	public void ForgetAttempt() => Try(() => File.Delete(attempts));

	/// <summary>On a desktop: copies of all that is not saved, now. Without such a document no folder is made.</summary>
	/// <returns>Whether there is a copy.</returns>
	public bool SaveUnsaved()
	{
		FinishWriting();
		BeginSave(inBackground: false);
		return written.Length > 0;
	}

	/// <summary>
	/// The same between two pieces of work: the text is taken now and written on another thread. The text of a document that has to be
	/// asked for, as a designer that writes its file anew, is left to <see cref="SaveUnsaved"/>; an earlier copy of it stays.
	/// </summary>
	public async Task SaveUnsavedAsync()
	{
		if (writing != null)
			return;
		BeginSave(inBackground: true);
		if (writing is not { } running)
			return;
		await running;
		if (writing == running)
			FinishWriting();
	}

	void BeginSave(bool inBackground)
	{
		onlyUnsaved = true;
		isInBackground = inBackground;
		incomplete = false;
		texts = [];
		Write();
	}

	/// <summary>Waits for what is written on another thread; nothing there needs this one.</summary>
	public void FinishWriting()
	{
		if (writing is not { } running)
			return;
		writing = null;
		TakeResult(running.GetAwaiter().GetResult());
	}

	void TakeResult(List<Draft>? failed)
	{
		incomplete |= failed is not { Count: 0 };
		if (failed == null)
			written = "";
		foreach (Draft draft in failed ?? [.. drafts.Values]) {
			// To be written again.
			draft.Text = null;
			draft.Version = null;
		}
	}

	/// <summary>Whether the last <see cref="SaveUnsaved"/> wrote a copy of all that is not saved.</summary>
	public bool HasAllUnsaved => written.Length > 0 && !incomplete;

	/// <summary>Now, as the IDE may end.</summary>
	public void Save()
	{
		if (last == null && timer.IsEnabled)
			Write();
	}

	/// <returns>How often it was tried to bring this session back.</returns>
	int CountAttempt()
	{
		int count = 1;
		Try(() => {
			if (File.Exists(attempts) && int.TryParse(File.ReadAllText(attempts), out int earlier))
				count += earlier;
			File.WriteAllText(attempts, count.ToString());
		});
		return count;
	}

	Session? Read()
	{
		try {
			return File.Exists(index) ? JsonSerializer.Deserialize<Session>(File.ReadAllText(index)) : null;
		} catch (Exception e) when (e is IOException or JsonException) {
			LoggingService.Warn("The last session cannot be read.", e);
			return null;
		}
	}

	bool IsOpened(Session session)
		=> session.Solution == null || !Path.Exists(session.Solution) || (SD.ProjectService.CurrentSolution != null || FolderWorkspace.Root != null) && SD.ProjectService.LoadingSolution == null
			|| DateTime.UtcNow - start > longestWait;

	void Restore()
	{
		if (last is not { } session)
			return;
		last = null;
		IViewContent? active = null;
		foreach (Document document in session.Documents) {
			IViewContent? view = null;
			if (!Try(() => view = Restore(document)))
				PutAside(document);
			if (document.IsActive)
				active = view;
		}
		Try(() => active?.WorkbenchWindow?.SelectWindow());
	}

	IViewContent? Restore(Document document)
	{
		string? text = document.Copy == null ? null : File.ReadAllText(Path.Combine(folder, document.Copy));
		if (text == null && !File.Exists(document.File))
			return null;
		IViewContent? view;
		if (text != null && (document.IsUntitled || HashOf(document.File) != document.Before)) {
			// Another program has changed or removed the file: its text and this one are both kept.
			string name = document.IsUntitled ? document.File : $"{Path.GetFileNameWithoutExtension(document.File)} (unsaved){Path.GetExtension(document.File)}";
			view = SD.FileService.NewFile(name, text) ?? throw new IOException("No editor for " + document.File);
		} else {
			view = SD.FileService.OpenFile(FileName.Create(document.File), switchToOpenedView: text != null);
			if (text != null) {
				if (SourceOf(view?.PrimaryFile) is not var (source, edited)) {
					if (view?.PrimaryFile is not { } file || file.CurrentView == null)
						throw new IOException("No text editor for " + document.File);
					using var stream = new MemoryStream(File.ReadAllBytes(Path.Combine(folder, document.Copy!)));
					file.CurrentView.Load(file, stream);
					file.MakeDirty();
					return view;
				}
				// The view that edits the file is the one that saves it.
				if (source.WorkbenchWindow != null)
					source.WorkbenchWindow.ActiveViewContent = source;
				if (edited.Text != text)
					edited.Text = text; // One step for Undo.
			}
		}
		if (EditorOf(view) is { } editor)
			editor.Caret.Offset = Math.Clamp(document.Caret, 0, editor.Document.TextLength);
		return view;
	}

	/// <summary>Text that is not brought back becomes a file that the user can open.</summary>
	void PutAside(Document document)
	{
		if (document.Copy == null)
			return;
		Try(() => {
			Directory.CreateDirectory(unsavedFolder);
			string target = Path.Combine(unsavedFolder, Path.GetFileName(document.File));
			File.Move(Path.Combine(folder, document.Copy), File.Exists(target) ? Path.Combine(unsavedFolder, document.Copy + "-" + Path.GetFileName(document.File)) : target);
		});
	}

	void Write()
	{
		if (!Try(WriteAll))
			incomplete = true;
	}

	void WriteAll()
	{
		if (SD.Workbench == null)
			return;
		var documents = new List<Document>();
		var open = new HashSet<OpenedFile>();
		foreach (IViewContent view in SD.Workbench.ViewContentCollection) {
			if (view.PrimaryFile is not { } file || !open.Add(file))
				continue;
			string name = file.IsUntitled ? Path.GetFileName(file.FileName) : file.FileName;
			Draft? draft = file.IsDirty || file.IsUntitled ? TryWriteCopy(file, name) : null;
			if (draft == null) {
				RemoveDraft(file);
				if (onlyUnsaved || !File.Exists(name))
					continue;
			}
			documents.Add(new(name, file.IsUntitled, draft?.Copy, draft?.Before, EditorOf(view)?.Caret.Offset ?? 0, SD.Workbench.ActiveViewContent?.PrimaryFile == file));
		}
		if (onlyUnsaved) {
			// A designer changes files that no document shows as its own, like Form1.Designer.cs.
			foreach (OpenedFile file in SD.FileService.OpenedFiles)
				if (file.IsDirty && !file.IsUntitled && open.Add(file) && TryWriteCopy(file, file.FileName) is { } draft)
					documents.Add(new(file.FileName, false, draft.Copy, draft.Before, 0, false));
			if (documents.Count == 0 && written.Length == 0)
				return;
		}
		foreach (OpenedFile closed in drafts.Keys.Except(open).ToArray())
			RemoveDraft(closed);

		string? solution = SD.ProjectService.CurrentSolution is { } current
			? new[] { current.FileName?.ToString(), current.Projects.FirstOrDefault()?.FileName?.ToString() }.FirstOrDefault(Path.Exists) : FolderWorkspace.Root;
		var session = new Session(solution, [.. documents]);
		string text = JsonSerializer.Serialize(session);
		if (text == written && texts.Count == 0)
			return;
		if (onlyUnsaved) {
			written = text;
			var pass = new Pass(session, texts);
			if (isInBackground)
				writing = Task.Run(() => Write(pass));
			else
				TakeResult(Write(pass));
			return;
		}
		Directory.CreateDirectory(folder);
		File.WriteAllText(index + ".new", text);
		File.Move(index + ".new", index, overwrite: true);
		written = text;
		var copies = documents.Select(document => document.Copy).ToHashSet();
		foreach (string file in Directory.GetFiles(folder, "*.copy"))
			if (!copies.Contains(Path.GetFileName(file)))
				File.Delete(file);
	}

	/// <summary>An IDE that ends while this runs leaves the older copies.</summary>
	/// <returns>Those that could not be written, or null if the list of them could not.</returns>
	List<Draft>? Write(Pass pass)
	{
		var failed = new List<Draft>();
		foreach (var (draft, text) in pass.Texts)
			if (!Try(() => Replace(Path.Combine(folder, draft.Copy), text)))
				failed.Add(draft);
		Document[] documents = [.. pass.Session.Documents.Where(document => File.Exists(Path.Combine(folder, document.Copy!)))];
		if (!Try(() => Replace(index, JsonSerializer.Serialize(pass.Session with { Documents = documents }))))
			return null;
		var copies = documents.Select(document => document.Copy).ToHashSet();
		Try(() => {
			foreach (string file in Directory.GetFiles(folder, "*.copy"))
				if (!copies.Contains(Path.GetFileName(file)))
					File.Delete(file);
		});
		return failed;
	}

	void Replace(string path, string text)
	{
		Directory.CreateDirectory(folder);
		using (var stream = new FileStream(path + ".new", FileMode.Create, FileAccess.Write)) {
			stream.Write(new UTF8Encoding(false).GetBytes(text));
			// On the disk before it takes the place of the older one, as the power may fail, too.
			stream.Flush(flushToDisk: true);
		}
		File.Move(path + ".new", path, overwrite: true);
	}

	Draft? RemoveDraft(OpenedFile file)
	{
		file.IsDirtyChanged -= DirtyChanged;
		return drafts.Remove(file, out Draft? draft) ? draft : null;
	}

	Draft AddDraft(OpenedFile file, Draft draft)
	{
		if (onlyUnsaved && !drafts.ContainsKey(file))
			file.IsDirtyChanged += DirtyChanged;
		return drafts[file] = draft;
	}

	/// <summary>On a desktop: a copy goes at once with the save of its file, or an IDE that ends before the next pass would offer the older text.</summary>
	void DirtyChanged(object? sender, EventArgs e)
	{
		if (sender is not OpenedFile { IsDirty: false, IsUntitled: false } file)
			return;
		// What is being written on the other thread would bring it back.
		FinishWriting();
		if (RemoveDraft(file) is { } draft && Path.Combine(folder, draft.Copy) is var copy && File.Exists(copy))
			Try(() => File.Delete(copy));
	}

	/// <summary>One text that cannot be copied leaves the others alone.</summary>
	Draft? TryWriteCopy(OpenedFile file, string name)
	{
		Draft? draft = drafts.GetValueOrDefault(file);
		if (!Try(() => draft = WriteCopy(file, name)))
			incomplete = true;
		return draft;
	}

	/// <returns>Null if nothing can tell its text.</returns>
	Draft? WriteCopy(OpenedFile file, string name)
	{
		drafts.TryGetValue(file, out Draft? draft);
		object? version = null;
		string text;
		var source = SourceOf(file);
		if (file.CurrentView is IPendingEdits designer && source?.View != file.CurrentView && Path.GetExtension(name) is not (".cs" or ".vb")) {
			if (designer.HasPendingEdits && !onlyUnsaved)
				return draft; // Its text comes later.
			if (onlyUnsaved && isInBackground) {
				incomplete = true;
				return draft;
			}
			using var stream = new MemoryStream();
			file.CurrentView.Save(file, stream);
			text = new StreamReader(new MemoryStream(stream.ToArray())).ReadToEnd();
		} else if (source is var (_, document)) {
			version = document.Version;
			if (draft != null && version != null && draft.Version == version)
				return draft;
			text = document.Text;
		} else if (onlyUnsaved && isInBackground) {
			incomplete = true;
			return draft;
		} else if (onlyUnsaved) {
			draft ??= NewDraft();
			Directory.CreateDirectory(folder);
			file.SaveCopyToDisk(FileName.Create(Path.Combine(folder, draft.Copy)));
			return AddDraft(file, draft);
		} else {
			return null;
		}
		draft ??= NewDraft();
		if (draft.Text != text && onlyUnsaved) {
			texts.Add((draft, text));
			draft.Text = text;
		} else if (draft.Text != text) {
			Directory.CreateDirectory(folder);
			File.WriteAllText(Path.Combine(folder, draft.Copy), text, new UTF8Encoding(false));
			draft.Text = text;
		}
		draft.Version = version;
		return AddDraft(file, draft);

		Draft NewDraft() => new() { Copy = $"{++lastCopy}.copy", Before = file.IsUntitled ? null : HashOf(name) };
	}

	/// <summary>The view with the text editor of a file, and its text.</summary>
	static (IViewContent View, IDocument Document)? SourceOf(OpenedFile? file)
	{
		if (file == null)
			return null;
		foreach (IViewContent view in file.RegisteredViewContents.OrderByDescending(view => view == file.CurrentView))
			if ((view.GetService(typeof(IFileDocumentProvider)) as IFileDocumentProvider)?.GetDocumentForFile(file) is { } document)
				return (view, document);
		return null;
	}

	static ITextEditor? EditorOf(IViewContent? view) => view?.GetService(typeof(ITextEditor)) as ITextEditor;

	static string? HashOf(string file) => File.Exists(file) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) : null;

	/// <summary>Losing a copy must not disturb the work.</summary>
	static bool Try(Action action)
	{
		try {
			action();
			return true;
		} catch (Exception e) {
			LoggingService.Warn("The session could not be kept or brought back completely.", e);
			return false;
		}
	}
}
