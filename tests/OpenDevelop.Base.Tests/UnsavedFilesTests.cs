using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Launchers;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What is left of unsaved text when the system ends the IDE with the user's session.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class UnsavedFilesTests : IDisposable
{
	readonly string root = Path.Combine(Path.GetTempPath(), "od-unsaved-" + Guid.NewGuid().ToString("N"));
	readonly Files files;
	readonly Projects projects;

	public UnsavedFilesTests()
	{
		SD.InitializeForUnitTests();
		Directory.CreateDirectory(root);
		var service = DispatchProxy.Create<IFileService, Files>();
		files = (Files)(object)service;
		SD.Services.AddService(typeof(IFileService), service);
		var workbench = DispatchProxy.Create<IWorkbench, Workbench>();
		((Workbench)(object)workbench).Files = files;
		SD.Services.AddService(typeof(IWorkbench), workbench);
		var projectService = DispatchProxy.Create<IProjectService, Projects>();
		projects = (Projects)(object)projectService;
		SD.Services.AddService(typeof(IProjectService), projectService);
	}

	public void Dispose()
	{
		LspServiceManager.ChangeFolder(null);
		UnsavedFiles.Forget(); // the restored folder holds its lock, and Windows deletes no open file
		SD.TearDownForUnitTests();
		Directory.Delete(root, true);
	}

	public class SameThread : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name == "InvokeIfRequired" ? ((Delegate)args![0]!).DynamicInvoke() : null;
	}

	[Fact]
	public void LaunchSettings_WithUnsavedTextInAnEditor_AreNotEdited()
	{
		SD.Services.AddService(typeof(IMessageLoop), DispatchProxy.Create<IMessageLoop, SameThread>());
		var path = Path.Combine(root, "launchSettings.json");
		const string saved = "{ \"profiles\": {} }";
		File.WriteAllText(path, saved);
		var editor = files.Open(path);
		editor.Document.Text = "{ \"profiles\": { \"typed\": {} } }";

		var refused = Assert.Throws<ICSharpCode.SharpDevelop.Project.LaunchSettingsEditException>(() => ICSharpCode.SharpDevelop.Project.LaunchSettingsEditor.AddProfileToFile(path, "A", null));
		Assert.Contains("unsaved changes", refused.Message);
		Assert.Throws<ICSharpCode.SharpDevelop.Project.LaunchSettingsEditException>(() => ICSharpCode.SharpDevelop.Project.LaunchSettingsEditor.WriteFile(path, saved + " "));
		Assert.Equal(saved, File.ReadAllText(path));

		files.Opened.Single().IsDirty = false;
		ICSharpCode.SharpDevelop.Project.LaunchSettingsEditor.AddProfileToFile(path, "A", null);
		Assert.Contains("\"A\"", File.ReadAllText(path));
	}

	public class Projects : DispatchProxy
	{
		public ISolution? Current;
		protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name == "get_CurrentSolution" ? Current : null;
	}

	public class OpenSolution : DispatchProxy
	{
		public string File = null!;
		protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch {
			"get_FileName" => FileName.Create(File),
			"get_Projects" => new NullSafeSimpleModelCollection<IProject>(),
			_ => null
		};
	}

	static ISolution SolutionOf(string file)
	{
		var solution = DispatchProxy.Create<ISolution, OpenSolution>();
		((OpenSolution)(object)solution).File = file;
		return solution;
	}

	public class Properties : DispatchProxy
	{
		public string Root = null!;
		protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name == "get_ConfigDirectory" ? DirectoryName.Create(Root) : null;
	}

	public class Messages : DispatchProxy
	{
		public int Questions;
		protected override object? Invoke(MethodInfo? method, object?[]? args)
		{
			if (method!.Name != "ShowCustomDialogAsync")
				throw new NotSupportedException(method.Name);
			Questions++;
			return Task.FromResult(0);
		}
	}

	public class Workbench : DispatchProxy
	{
		public Files Files = null!;
		protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch {
			"get_ViewContentCollection" => Files.Views.ToArray(),
			_ => null
		};
	}

	public class Files : DispatchProxy
	{
		public readonly List<IViewContent> Views = new();
		public readonly List<OpenedFile> Opened = new();
		public readonly List<(string Name, string Text)> New = new();

		public Editor Open(string path, bool hasDocument = true)
		{
			var file = new SimpleOpenedFile(path);
			var view = new Editor(file, hasDocument);
			file.SwitchedToView(view);
			Views.Add(view);
			Opened.Add(file);
			return view;
		}

		protected override object? Invoke(MethodInfo? method, object?[]? args)
		{
			switch (method!.Name) {
				case "get_OpenedFiles":
					return Opened;
				case "GetOpenedFile":
					return Opened.FirstOrDefault(file => file.FileName == (FileName)args![0]!);
				case "OpenFile":
					return Views.FirstOrDefault(view => view.PrimaryFileName == (FileName)args![0]!) ?? Open((FileName)args![0]!);
				case "NewFile":
					New.Add(((string)args![0]!, (string)args[1]!));
					return Views.First();
				default:
					throw new NotSupportedException(method.Name);
			}
		}
	}

	/// <summary>A text editor, or with <paramref name="hasDocument"/> false a view that only loads and saves.</summary>
	public sealed class Editor : AbstractViewContent, IFileDocumentProvider
	{
		readonly bool hasDocument;
		public readonly TextDocument Document = new();
		public bool CannotSave;
		public Editor(OpenedFile file, bool hasDocument)
		{
			this.hasDocument = hasDocument;
			Files.Add(file);
			file.RegisterView(this);
			Document.TextChanged += (_, _) => file.MakeDirty();
		}
		public override object Control => null!;
		public override void Load(OpenedFile file, Stream stream) => Document.Text = new StreamReader(stream).ReadToEnd();
		public override void Save(OpenedFile file, Stream stream)
		{
			if (CannotSave)
				throw new IOException("Cannot save.");
			var writer = new StreamWriter(stream);
			writer.Write(Document.Text);
			writer.Flush();
		}
		public IDocument? GetDocumentForFile(OpenedFile file) => hasDocument && file == PrimaryFile ? Document : null;
		public override object? GetService(Type serviceType) => serviceType == typeof(IFileDocumentProvider) ? this : null;
	}

	string Write(string name, string text)
	{
		string path = Path.Combine(root, name);
		File.WriteAllText(path, text);
		return path;
	}

	LastSession NewRun(string copies) => new(copies, root, SessionPart.Nothing);
	LastSession NextStart(string copies)
	{
		files.Views.Clear();
		files.Opened.Clear();
		return new(copies, root, SessionPart.WithUnsavedText);
	}

	[UIFact]
	public void UnsavedText_ComesBack_AndTheFileIsNotTouched()
	{
		string changed = Write("a.txt", "old"), saved = Write("b.txt", "same"), copies = Path.Combine(root, "copies");
		files.Open(changed).Document.Text = "typed ü";
		files.Open(saved);

		Assert.True(NewRun(copies).SaveUnsaved());
		Assert.Equal("old", File.ReadAllText(changed));

		var next = NextStart(copies);
		Assert.Equal(new[] { changed }, next.UnsavedDocuments);
		next.RestoreUnsaved();

		var view = (Editor)Assert.Single(files.Views);
		Assert.Equal("typed ü", view.Document.Text);
		Assert.True(view.PrimaryFile.IsDirty);
		Assert.Equal("old", File.ReadAllText(changed));
	}

	[UIFact]
	public void AFileThatWasChangedMeanwhile_KeepsItsText()
	{
		string path = Write("a.txt", "old"), copies = Path.Combine(root, "copies");
		files.Open(path).Document.Text = "typed";
		NewRun(copies).SaveUnsaved();
		File.WriteAllText(path, "by another program");

		var next = NextStart(copies);
		files.Open(Write("other.txt", ""));
		next.RestoreUnsaved();

		Assert.Equal(new[] { ("a (unsaved).txt", "typed") }, files.New);
		Assert.Equal("by another program", File.ReadAllText(path));
	}

	[UIFact]
	public void AFileOfADesigner_IsKeptToo()
	{
		string code = Write("Form1.cs", "code"), designed = Write("Form1.Designer.cs", "old"), copies = Path.Combine(root, "copies");
		files.Open(code);
		files.Open(designed, hasDocument: false).Document.Text = "with a button";
		files.Views.RemoveAt(1); // no document shows it as its own

		Assert.True(NewRun(copies).SaveUnsaved());
		var next = NextStart(copies);
		Assert.Equal(new[] { designed }, next.UnsavedDocuments);
		next.RestoreUnsaved();
		Assert.Equal("with a button", ((Editor)files.Views.Single()).Document.Text);
	}

	[UIFact]
	public void RestoredText_ThatIsStillUnsavedAtTheNextEnd_IsOfferedOnce()
	{
		string path = Write("a.txt", "old"), folders = Path.Combine(root, "unsaved");
		files.Open(path).Document.Text = "typed";
		using (var first = UnsavedFiles.Folder.Create(folders))
			Assert.True(NewRun(first.Path).SaveUnsaved());

		var restored = UnsavedFiles.Folder.TakeLeft(folders);
		NextStart(restored.Single().Path).RestoreUnsaved();
		((Editor)files.Views.Single()).Document.Text = "typed more";
		using (var second = UnsavedFiles.Folder.Create(folders))
			Assert.True(UnsavedFiles.SaveInPlaceOf(restored, NewRun(second.Path)));

		Assert.Empty(restored);
		var left = Assert.Single(UnsavedFiles.Folder.TakeLeft(folders));
		NextStart(left.Path).RestoreUnsaved();
		Assert.Equal("typed more", ((Editor)files.Views.Single()).Document.Text);
		left.Dispose();
	}

	[UIFact]
	public void RestoredText_StaysWhenItCannotBeCopiedAgain()
	{
		string good = Write("a.txt", "old"), bad = Write("b.res", "old"), folders = Path.Combine(root, "unsaved");
		files.Open(good).Document.Text = "typed";
		files.Open(bad, hasDocument: false).Document.Text = "designed";
		var older = UnsavedFiles.Folder.Create(folders);
		Assert.True(NewRun(older.Path).SaveUnsaved());

		((Editor)files.Views[1]).CannotSave = true;
		var restored = new List<UnsavedFiles.Folder> { older };
		using (var second = UnsavedFiles.Folder.Create(folders))
			Assert.True(UnsavedFiles.SaveInPlaceOf(restored, NewRun(second.Path)));

		Assert.Equal(older, Assert.Single(restored));
		Assert.Equal(new[] { good, bad }, new LastSession(older.Path, root, SessionPart.WithUnsavedText).UnsavedDocuments);
		older.Dispose();
	}

	void UseConfiguration()
	{
		var properties = DispatchProxy.Create<IPropertyService, Properties>();
		((Properties)(object)properties).Root = root;
		SD.Services.RemoveService(typeof(IPropertyService));
		SD.Services.AddService(typeof(IPropertyService), properties);
	}

	/// <summary>What the timer does, and what a crash after it leaves.</summary>
	[UIFact]
	public async Task WhileTheIdeRuns_ChangedTextIsCopied_AndItsCopyGoesWhenItIsSaved()
	{
		UseConfiguration();
		string first = Write("a.txt", "old a"), second = Write("b.txt", "old b"), unsaved = Path.Combine(root, "unsaved");
		string[] Copies() => [.. Directory.GetFiles(unsaved, "*.copy", SearchOption.AllDirectories).Select(File.ReadAllText).Order()];
		Editor a = files.Open(first), b = files.Open(second);
		await UnsavedFiles.SaveChangesAsync();
		Assert.False(Directory.Exists(unsaved)); // nothing is changed

		a.Document.Text = "typed a";
		b.Document.Text = "typed b";
		await UnsavedFiles.SaveChangesAsync();
		Assert.Equal(["typed a", "typed b"], Copies());
		b.Document.Text = "typed more";
		await UnsavedFiles.SaveChangesAsync();
		Assert.Equal(["typed a", "typed more"], Copies());
		Assert.Equal("old a", File.ReadAllText(first));

		// Without a change nothing is written again.
		string list = Directory.GetFiles(unsaved, "session.json", SearchOption.AllDirectories).Single();
		var untouched = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		foreach (string file in Directory.GetFiles(Path.GetDirectoryName(list)!))
			File.SetLastWriteTimeUtc(file, untouched);
		await UnsavedFiles.SaveChangesAsync();
		Assert.All(Directory.GetFiles(Path.GetDirectoryName(list)!), file => Assert.Equal(untouched, File.GetLastWriteTimeUtc(file)));

		files.Opened[0].IsDirty = false; // saved
		await UnsavedFiles.SaveChangesAsync();
		Assert.Equal(["typed more"], Copies());

		// The IDE is gone now.
		string left = Path.Combine(root, "left");
		Directory.CreateDirectory(left);
		foreach (string file in Directory.GetFiles(Path.GetDirectoryName(list)!))
			File.Copy(file, Path.Combine(left, Path.GetFileName(file)));
		UnsavedFiles.Forget();
		Assert.Empty(Directory.GetFileSystemEntries(unsaved));
		var next = NextStart(left);
		Assert.Equal([second], next.UnsavedDocuments);
		next.RestoreUnsaved();
		Assert.Equal("typed more", ((Editor)files.Views.Single()).Document.Text);
		Assert.True(files.Opened.Single().IsDirty);
		Assert.Equal("old b", File.ReadAllText(second));
	}

	/// <summary>A designer is not asked for its text while the user works, and what was copied of it before stays.</summary>
	[UIFact]
	public async Task WhileTheIdeRuns_OnlyTheEndAsksADesigner()
	{
		string text = Write("a.txt", "old"), designed = Write("b.res", "old"), copies = Path.Combine(root, "copies");
		files.Open(text).Document.Text = "typed";
		files.Open(designed, hasDocument: false).Document.Text = "designed";
		var run = NewRun(copies);
		await run.SaveUnsavedAsync();
		Assert.False(run.HasAllUnsaved);
		Assert.Single(Directory.GetFiles(copies, "*.copy"));

		Assert.True(run.SaveUnsaved());
		Assert.True(run.HasAllUnsaved);
		await run.SaveUnsavedAsync();
		Assert.False(run.HasAllUnsaved);
		Assert.Equal(["designed", "typed"], Directory.GetFiles(copies, "*.copy").Select(File.ReadAllText).Order());
	}

	/// <summary>The end of the session may come while the timer writes, and a text that could not be written is tried again.</summary>
	[UIFact]
	public async Task ACopyThatFailed_IsWrittenTheNextTime()
	{
		string copies = Path.Combine(root, "copies");
		var editor = files.Open(Write("a.txt", "old"));
		editor.Document.Text = "typed";
		var run = NewRun(copies);
		File.WriteAllText(copies, "in the way of the folder");
		await run.SaveUnsavedAsync();
		Assert.False(run.HasAllUnsaved);
		File.Delete(copies);

		Task saving = run.SaveUnsavedAsync();
		editor.Document.Text = "typed more";
		Assert.True(run.SaveUnsaved());
		Assert.True(run.HasAllUnsaved);
		await saving;
		Assert.Equal("typed more", File.ReadAllText(Assert.Single(Directory.GetFiles(copies, "*.copy"))));
	}

	[UIFact]
	public async Task TheQuestion_WaitsForTheStartScreen()
	{
		UseConfiguration();
		var service = DispatchProxy.Create<IMessageService, Messages>();
		var messages = (Messages)(object)service;
		SD.Services.AddService(typeof(IMessageService), service);
		files.Open(Write("a.txt", "old")).Document.Text = "typed";
		using (var last = UnsavedFiles.Folder.Create(Path.Combine(root, "unsaved")))
			Assert.True(NewRun(last.Path).SaveUnsaved());
		files.Views.Clear();
		files.Opened.Clear();

		var splashClosed = new TaskCompletionSource();
		Task offer = UnsavedFiles.OfferAsync(splashClosed.Task, NothingToOpen);
		Assert.Equal(0, messages.Questions);
		splashClosed.SetResult();
		await offer;

		Assert.Equal(1, messages.Questions);
		Assert.Equal("typed", ((Editor)files.Views.Single()).Document.Text);
	}

	static Task NothingToOpen(IReadOnlyList<string> paths)
	{
		Assert.Empty(paths);
		return Task.CompletedTask;
	}

	/// <summary>After a crash the restored files belong to what was open, unless the user has opened something else.</summary>
	[UITheory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public async Task TheSolutionOrFolder_OpensBeforeItsUnsavedFiles(bool isFolder, bool isAnotherOpen)
	{
		UseConfiguration();
		SD.Services.AddService(typeof(IMessageService), DispatchProxy.Create<IMessageService, Messages>());
		string workspace = isFolder ? root : Write("App.sln", "");
		if (isFolder)
			LspServiceManager.ChangeFolder(new FolderWorkspace.Session(root));
		else
			projects.Current = SolutionOf(workspace);
		files.Open(Write("a.txt", "old")).Document.Text = "typed";
		using (var last = UnsavedFiles.Folder.Create(Path.Combine(root, "unsaved")))
			Assert.True(NewRun(last.Path).SaveUnsaved());
		files.Views.Clear();
		files.Opened.Clear();
		LspServiceManager.ChangeFolder(null);
		projects.Current = isAnotherOpen ? SolutionOf(Write("Other.sln", "")) : null;

		var opened = new List<string>();
		await UnsavedFiles.OfferAsync(Task.CompletedTask, async paths => {
			Assert.Empty(files.Views);
			await Task.Yield(); // a solution loads in the background
			Assert.Empty(files.Views);
			opened.AddRange(paths);
		});

		Assert.Equal(isAnotherOpen ? [] : [workspace], opened);
		Assert.Equal("typed", ((Editor)files.Views.Single()).Document.Text);
	}

	/// <summary>The IDE may end before the timer comes again.</summary>
	[UIFact]
	public async Task ACopy_GoesAtOnceWhenItsFileIsSaved()
	{
		string first = Write("a.txt", "old a"), second = Write("b.txt", "old b"), copies = Path.Combine(root, "copies");
		Editor a = files.Open(first), b = files.Open(second);
		a.Document.Text = "typed a";
		b.Document.Text = "typed b";
		var run = NewRun(copies);
		await run.SaveUnsavedAsync();

		a.Document.Text = "saved a";
		files.Opened[0].IsDirty = false;
		Assert.Equal("typed b", File.ReadAllText(Assert.Single(Directory.GetFiles(copies, "*.copy"))));

		// Also while it is written.
		b.Document.Text = "typed more";
		Task saving = run.SaveUnsavedAsync();
		files.Opened[1].IsDirty = false;
		Assert.Empty(Directory.GetFiles(copies, "*.copy"));
		await saving;
		Assert.Empty(Directory.GetFiles(copies, "*.copy"));

		// Changed again, it is copied again.
		a.Document.Text = "typed again";
		await run.SaveUnsavedAsync();
		Assert.Equal("typed again", File.ReadAllText(Assert.Single(Directory.GetFiles(copies, "*.copy"))));
	}

	[UIFact]
	public async Task ACopy_ThatTheFileHasAlready_IsNotOffered()
	{
		UseConfiguration();
		var service = DispatchProxy.Create<IMessageService, Messages>();
		var messages = (Messages)(object)service;
		SD.Services.AddService(typeof(IMessageService), service);
		string path = Write("a.txt", "old"), gone = Write("b.txt", "old"), unsaved = Path.Combine(root, "unsaved");
		files.Open(path).Document.Text = "typed";
		files.Open(gone).Document.Text = "typed too";
		using (var last = UnsavedFiles.Folder.Create(unsaved)) {
			Assert.True(NewRun(last.Path).SaveUnsaved());
			File.Delete(Directory.GetFiles(last.Path, "*.copy").Single(file => File.ReadAllText(file) == "typed too"));
		}
		File.WriteAllText(path, "typed");
		files.Views.Clear();
		files.Opened.Clear();

		await UnsavedFiles.OfferAsync(Task.CompletedTask, NothingToOpen);
		Assert.Equal(0, messages.Questions);
		Assert.Empty(files.Views);
		Assert.Empty(Directory.GetFileSystemEntries(unsaved));
	}

	[UIFact]
	public void NothingUnsaved_LeavesNothing()
	{
		files.Open(Write("a.txt", "old"));
		string copies = Path.Combine(root, "copies");
		Assert.False(NewRun(copies).SaveUnsaved());
		Assert.False(Directory.Exists(copies));
	}

	[Fact]
	public void TheCopiesOfARunningIde_AreNotOffered()
	{
		string folders = Path.Combine(root, "unsaved");
		var running = UnsavedFiles.Folder.Create(folders);
		Assert.Empty(UnsavedFiles.Folder.TakeLeft(folders));

		running.Dispose(); // it ended
		var left = Assert.Single(UnsavedFiles.Folder.TakeLeft(folders));
		Assert.Equal(running.Path, left.Path);
		Assert.Empty(UnsavedFiles.Folder.TakeLeft(folders)); // a second one that starts now
		if (!OperatingSystem.IsWindows())
			Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(left.Path));
		left.Delete();
		Assert.Empty(Directory.GetFileSystemEntries(folders));
	}
}
