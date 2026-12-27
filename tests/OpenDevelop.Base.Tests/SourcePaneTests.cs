using System;
using System.IO;
using System.Text;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>In a split document the source shows the text of the design after each edit, not only when it is clicked.</summary>
public class SourcePaneTests
{
	class DesignView : AbstractViewContent
	{
		public override object Control => null!;
		public string Loaded = "";
		public override void Load(OpenedFile file, Stream stream) => Loaded = new StreamReader(stream).ReadToEnd();
		public override void Save(OpenedFile file, Stream stream) => stream.Write(Encoding.UTF8.GetBytes("<Saved />"));
	}

	sealed class SourceView : DesignView, IFileDocumentProvider
	{
		public readonly TextDocument Document = new();
		public int Loads;
		public bool Fails;
		public SourceView() => Services.AddService(typeof(IFileDocumentProvider), this);
		public IDocument GetDocumentForFile(OpenedFile file) => Document;
		public override void Load(OpenedFile file, Stream stream)
		{
			if (Fails) throw new IOException("test");
			Loads++;
			Document.Text = new StreamReader(stream).ReadToEnd();
		}
	}

	static (SimpleOpenedFile File, DesignView Design, SourceView Source) Open()
	{
		var file = new SimpleOpenedFile(Path.Combine(Path.GetTempPath(), "od-source-pane.xaml"));
		file.SetData(Encoding.UTF8.GetBytes("<Old />"));
		var (design, source) = (new DesignView(), new SourceView());
		file.RegisterView(source);
		file.RegisterView(design);
		file.SwitchedToView(design);
		return (file, design, source);
	}

	[Fact]
	public void TheShownSource_GetsTheTextOnce_AndTheDesignStaysTheActiveView()
	{
		var (file, design, source) = Open();
		SourcePane.ShowText(file, design, "<Neu Text=\"äö\" />", _ => true);
		SourcePane.ShowText(file, design, "<Neu Text=\"äö\" />", _ => true);
		Assert.Equal("<Neu Text=\"äö\" />", source.Document.Text);
		Assert.Equal(1, source.Loads);
		Assert.Same(design, file.CurrentView);
	}

	[Fact]
	public void AHiddenSource_IsLeftAlone()
	{
		var (file, design, source) = Open();
		SourcePane.ShowText(file, design, "<New />", _ => false);
		SourcePane.ShowText(file, design, "<New />");
		Assert.Equal(0, source.Loads);
	}

	[Fact]
	public void ASourceThatIsActive_KeepsItsText()
	{
		var (file, design, source) = Open();
		file.SwitchedToView(source);
		source.Document.Text = "<Typed />";
		SourcePane.ShowText(file, design, "<New />", _ => true);
		Assert.Equal("<Typed />", source.Document.Text);
	}

	[Fact]
	public void ASourceThatCannotLoad_DoesNotFailTheEdit()
	{
		var (file, design, source) = Open();
		source.Fails = true;
		SourcePane.ShowText(file, design, "<New />", _ => true);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AChangeFromOutside_ReachesTheSourceBesideTheActiveDesign(bool sourceFails)
	{
		string path = Path.Combine(Path.GetTempPath(), "od-source-pane-" + Guid.NewGuid().ToString("N") + ".xaml");
		File.WriteAllText(path, "<Old />");
		try {
			var file = new SimpleOpenedFile(path);
			var (design, source) = (new DesignView(), new SourceView());
			source.SecondaryViewContents.Add(design);
			file.RegisterView(source);
			file.RegisterView(design);
			file.SwitchedToView(source);
			file.SwitchedToView(design);
			source.Fails = sourceFails;
			File.WriteAllText(path, "<Outside />");

			file.ReloadFromDisk();

			Assert.Equal("<Outside />", design.Loaded);
			Assert.Equal(sourceFails ? "<Old />" : "<Outside />", source.Document.Text);
			Assert.Same(design, file.CurrentView);
			Assert.False(file.IsDirty);

			// The other way round the design follows by itself, once the text rests.
			if (sourceFails)
				return;
			file.SwitchedToView(source);
			design.Loaded = "";
			File.WriteAllText(path, "<Later />");
			file.ReloadFromDisk();
			Assert.Equal("<Later />", source.Document.Text);
			Assert.Equal("", design.Loaded);
		} finally {
			File.Delete(path);
		}
	}
}
