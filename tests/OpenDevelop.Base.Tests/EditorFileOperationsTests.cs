using System;
using System.IO;
using System.Reflection;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Editor.Commands;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What a refactoring or a designer does to code that is open in an editor.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class EditorFileOperationsTests : IDisposable
{
	const string Saved = "class A\n{\n\tvoid F()\n\t{\n\t\tint x = 1;\n\t}\n}\n";
	readonly string path = Path.Combine(Path.GetTempPath(), "od-edit-" + Guid.NewGuid().ToString("N") + ".cs");

	public EditorFileOperationsTests() => SD.InitializeForUnitTests();

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		File.Delete(path);
	}

	/// <summary>The one open file.</summary>
	public class OpenFiles : DispatchProxy
	{
		public ITextEditor Editor = null!;
		public bool? Shown;
		protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch {
			"GetFileContent" => Editor.Document.CreateSnapshot(),
			"OpenFile" => Open((bool)args![1]!),
			_ => throw new NotSupportedException(method.Name)
		};

		IViewContent Open(bool switchToOpenedView)
		{
			Shown = switchToOpenedView;
			return View(Editor);
		}

		static IViewContent View(ITextEditor editor)
		{
			var view = DispatchProxy.Create<IViewContent, OpenView>();
			((OpenView)(object)view).Editor = editor;
			return view;
		}
	}

	public class OpenView : DispatchProxy
	{
		public ITextEditor Editor = null!;
		protected override object? Invoke(MethodInfo? method, object?[]? args)
			=> method!.Name == "GetService" && (Type)args![0]! == typeof(ITextEditor) ? Editor : throw new NotSupportedException(method.Name);
	}

	[UIFact]
	public void AnEditOfARefactoring_KeepsUnsavedTextAndTheMarks()
	{
		File.WriteAllText(path, Saved);
		var document = new TextDocument(Saved);
		var editor = new AvalonEditTextEditorAdapter(new TextEditor { Document = document });
		var files = DispatchProxy.Create<IFileService, OpenFiles>();
		((OpenFiles)(object)files).Editor = editor;
		SD.Services.AddService(typeof(IFileService), files);
		var mark = new BookmarkBase { Location = new TextLocation(5, 3), Document = document };
		document.Insert(0, "// typed\n");
		document.UndoStack.ClearAll();

		// The place counts in the text of the editor: behind "class A".
		var place = new ICSharpCode.SharpDevelop.LanguageServices.TextPosition(2, 8);
		RenameSymbolCommand.ApplyEdits(path, new[] { new TextEdit(new TextSpan(place, place), " : IA") });

		Assert.False(((OpenFiles)(object)files).Shown); // Rename Symbol left the last changed file in front
		Assert.Equal("// typed\n" + Saved.Replace("class A", "class A : IA"), document.Text);
		Assert.Equal(6, mark.Location.Line);
		Assert.NotNull(mark.Anchor);
		document.UndoStack.Undo();
		Assert.Equal("// typed\n" + Saved, document.Text);
		Assert.False(document.UndoStack.CanUndo);
	}

	[UIFact]
	public void AHandlerPutIntoTheCode_LeavesTheBreakpoints()
	{
		var document = new TextDocument(Saved);
		var mark = new BookmarkBase { Location = new TextLocation(5, 3), Document = document };
		EditorFileOperations.ReplaceText(new AvalonEditTextEditorAdapter(new TextEditor { Document = document }),
			Saved.Replace("{\n\tvoid F", "{\n\tvoid button1_Click()\n\t{\n\t}\n\n\tvoid F"));
		Assert.NotNull(mark.Anchor);
		Assert.Equal(9, mark.Location.Line);
	}
}
