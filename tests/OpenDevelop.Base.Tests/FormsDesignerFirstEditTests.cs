using System;
using System.IO;
using System.Text;
using ICSharpCode.FormsDesigner;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The design beside the code is shown, and takes a drop from the Toolbox, before it was ever the active view. No view owns
// Form1.Designer.cs then.
public class FormsDesignerFirstEditTests
{
	const string Edited = "class Form1 { /* button1 ü */ }";

	sealed class DesignView(DesignerSourceCodeStorage storage) : AbstractViewContent
	{
		public string Loaded = "";
		public override object Control => null!;
		public override void Load(OpenedFile file, Stream stream) => Loaded = new StreamReader(stream).ReadToEnd();
		public override void Save(OpenedFile file, Stream stream) => storage.SaveFile(file, stream);
	}

	static void OnFile(Action<SimpleOpenedFile, DesignerSourceCodeStorage, DesignView> test)
	{
		string folder = Path.Combine(Path.GetTempPath(), "od-first-edit-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(folder);
		try {
			string path = Path.Combine(folder, "Form1.Designer.cs");
			File.WriteAllText(path, "class Form1 { }");
			var file = new SimpleOpenedFile(path);
			var storage = new DesignerSourceCodeStorage();
			storage.AddFile(file, new UTF8Encoding(false));
			var view = new DesignView(storage);
			file.RegisterView(view);
			test(file, storage, view);
		} finally {
			Directory.Delete(folder, true);
		}
	}

	[Fact]
	public void EditBeforeTheDesignWasActive_IsStillThereWhenItBecomesActive() => OnFile((file, storage, view) => {
		storage.Edit(file, Edited);
		Assert.True(file.IsDirty);

		file.SwitchedToView(view);

		Assert.Equal(Edited, view.Loaded);
		Assert.True(file.IsDirty);
	});

	[Fact]
	public void EditsBeforeTheDesignWasActive_AreInTheFileThatIsSaved() => OnFile((file, storage, view) => {
		storage.Edit(file, "class Form1 { /* first */ }");
		storage.Edit(file, Edited);

		using var content = file.OpenRead();
		Assert.Equal(Edited, new StreamReader(content).ReadToEnd());
	});

	[Fact]
	public void EditInTheActiveDesign_IsSavedByTheView() => OnFile((file, storage, view) => {
		file.SwitchedToView(view);
		storage.Edit(file, Edited);

		var copy = ICSharpCode.Core.FileName.Create(file.FileName + ".copy");
		file.SaveCopyToDisk(copy);
		Assert.Equal(Edited, File.ReadAllText(copy));
		Assert.True(file.IsDirty);
	});
}
