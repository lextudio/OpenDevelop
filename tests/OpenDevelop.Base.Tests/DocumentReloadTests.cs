using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.WpfDesign.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What a designer's edit does to the source beside it: the marks of changed lines, and the star of the file.</summary>
public class DocumentReloadTests
{
	/// <summary>Sees what the margin with the marks of changed lines sees.</summary>
	sealed class Tracker : ILineTracker
	{
		public bool Rebuilt;
		public readonly HashSet<int> Lines = new();
		public void BeforeRemoveLine(DocumentLine line) => Lines.Add(line.LineNumber);
		public void SetLineLength(DocumentLine line, int newTotalLength) => Lines.Add(line.LineNumber);
		public void LineInserted(DocumentLine insertionPos, DocumentLine newLine) => Lines.Add(newLine.LineNumber);
		public void RebuildDocument() => Rebuilt = true;
		public void ChangeComplete(DocumentChangeEventArgs e) { }
	}

	const string Old = "<Grid>\r\n  <Button Width=\"10\" />\r\n  <TextBox />\r\n</Grid>\r\n";

	// A line that comes or goes also touches the one after it, as it does when it is typed.
	[Theory]
	[InlineData("<Grid>\r\n  <Button Width=\"120\" />\r\n  <TextBox />\r\n</Grid>\r\n", new[] { 2 })]
	[InlineData("<Grid>\r\n  <Button Width=\"10\" />\r\n</Grid>\r\n", new[] { 3, 4 })]
	[InlineData("<Grid>\r\n  <Button Width=\"10\" />\r\n  <TextBox />\r\n  <Label />\r\n</Grid>\r\n", new[] { 4, 5 })]
	[InlineData("<Grid>\n  <Button Width=\"10\" />\r\n  <TextBox />\r\n</Grid>\r\n", new[] { 1, 2 })]
	[InlineData(Old, new int[0])]
	public void OnlyTheChangedLines_AreTouched(string text, int[] lines)
	{
		foreach (var moveAnchors in new[] { true, false }) {
			var document = new TextDocument(Old);
			var tracker = new Tracker();
			document.LineTrackers.Add(tracker);
			DocumentReload.ReplaceChangedPart(document, text, moveAnchors);
			Assert.Equal(text, document.Text);
			Assert.False(tracker.Rebuilt);
			Assert.Subset(lines.ToHashSet(), tracker.Lines);
			document.UndoStack.Undo();
			Assert.Equal(Old, document.Text);
		}
	}

	/// <summary>A new button of a form: lines in InitializeComponent and a field at the end of the class.</summary>
	[Fact]
	public void LinesBetweenTwoChanges_AreNotTouched()
	{
		const string code = "init {\r\n}\r\n\r\nother {\r\n}\r\n\r\nTextBox text;\r\n}\r\n";
		var text = code.Replace("init {\r\n", "init {\r\n  button = new Button();\r\n").Replace("text;\r\n", "text;\r\nButton button;\r\n");
		var document = new TextDocument(code);
		var tracker = new Tracker();
		document.LineTrackers.Add(tracker);
		DocumentReload.ReplaceChangedPart(document, text, moveAnchors: true);
		Assert.Equal(text, document.Text);
		// The numbers while the text changes, from its end: the field came before the line of the button did.
		Assert.Subset(new HashSet<int> { 2, 3, 8, 9 }, tracker.Lines);
		document.UndoStack.Undo();
		Assert.Equal(code, document.Text);
	}

	[Fact]
	public void AnAnchorBetweenTwoChanges_StaysAtItsText()
	{
		var document = new TextDocument(Old);
		var anchor = document.CreateAnchor(Old.IndexOf("TextBox", StringComparison.Ordinal));
		var text = Old.Replace("10", "1200").Replace("</Grid>", "  <Label />\r\n</Grid>");
		DocumentReload.ReplaceChangedPart(document, text, moveAnchors: true);
		Assert.Equal(text, document.Text);
		Assert.Equal(text.IndexOf("TextBox", StringComparison.Ordinal), anchor.Offset);
	}

	[Theory]
	[InlineData("", "abc")]
	[InlineData("abc", "")]
	[InlineData("aa", "aaa")]
	[InlineData("a\r\n\r\nb", "a\r\nb")]
	[InlineData("a\r\nb", "a\rb")]
	[InlineData("a\nb", "a\r\nb")]
	public void TheResult_IsTheNewText(string before, string after)
	{
		foreach (var moveAnchors in new[] { true, false }) {
			var document = new TextDocument(before);
			DocumentReload.ReplaceChangedPart(document, after, moveAnchors);
			Assert.Equal(after, document.Text);
			Assert.Equal(new TextDocument(after).LineCount, document.LineCount);
		}
	}

	sealed class View : AbstractViewContent
	{
		public override object Control => null!;
		public override void Load(OpenedFile file, Stream stream) { }
		public override void Save(OpenedFile file, Stream stream) { }
	}

	static (SimpleOpenedFile File, SavedText Saved, View Other) Open()
	{
		var file = new SimpleOpenedFile(Path.Combine(Path.GetTempPath(), "od-saved-text.xaml"));
		file.SetData(Encoding.UTF8.GetBytes("0"));
		file.IsDirty = false;
		var (design, other) = (new View(), new View());
		file.RegisterView(other);
		file.RegisterView(design);
		file.SwitchedToView(design);
		var saved = new SavedText(file, design);
		saved.Exchanged("0");
		return (file, saved, other);
	}

	static void Step(OpenedFile file, SavedText saved, string text)
	{
		file.MakeDirty();
		saved.SteppedTo(text);
	}

	[Fact]
	public void SteppingBackToTheSavedText_LeavesNoUnsavedChange()
	{
		var (file, saved, _) = Open();
		file.MakeDirty();
		saved.Exchanged("1");
		file.IsDirty = false; // saved
		Step(file, saved, "0");
		Assert.True(file.IsDirty);
		Step(file, saved, "1");
		Assert.False(file.IsDirty);
		Step(file, saved, "0");
		Assert.True(file.IsDirty);
	}

	[Fact]
	public void ATextOnlyHandedToAnotherView_IsNotTheSavedOne()
	{
		var (file, saved, _) = Open();
		file.MakeDirty();
		saved.Exchanged("1");
		Step(file, saved, "0");
		Assert.False(file.IsDirty);
		Step(file, saved, "1");
		Assert.True(file.IsDirty);
	}

	[Fact]
	public void AfterAnotherViewSaved_TheOldTextIsAChange()
	{
		var (file, saved, other) = Open();
		file.MakeDirty();
		file.SwitchedToView(other);
		file.IsDirty = false; // saved by the other view
		Step(file, saved, "0");
		Assert.True(file.IsDirty);
	}
}
