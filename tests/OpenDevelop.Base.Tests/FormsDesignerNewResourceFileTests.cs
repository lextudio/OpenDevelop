using System;
using System.Collections.Generic;
using System.IO;
using ICSharpCode.Core;
using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Base.Tests;
using Xunit;

namespace ICSharpCode.FormsDesigner
{
	/// <summary>What <see cref="ResourceStore"/> needs of the designer, whose own class is not in this assembly: an active design that takes
	/// a new file at once and does not load what is unchanged.</summary>
	sealed class FormsDesignerViewContent(FileName primaryFileName) : AbstractViewContent
	{
		public ResourceStore Resources = null!;
		public int Loads;
		public List<OpenedFile> Added = new();
		public new FileName PrimaryFileName => primaryFileName;
		public override object Control => null!;

		internal void AddResourceFile(OpenedFile file)
		{
			Added.Add(file);
			Files.Add(file);
			if (file.CurrentView != this)
				file.SwitchedToView(this);
		}

		public override void Load(OpenedFile file, Stream stream)
		{
			using var content = new MemoryStream();
			stream.CopyTo(content);
			if (Resources.IsUnchanged(file, content.ToArray()))
				return;
			Loads++;
			Resources.Load(file, new MemoryStream(content.ToArray()));
		}

		public override void Save(OpenedFile file, Stream stream) => Resources.Save(file, stream);
	}
}

namespace OpenDevelop.Base.Tests
{
	/// <summary>A picture pasted into a form without a .resx file: the designer makes one while the design is shown.</summary>
	public sealed class FormsDesignerNewResourceFileTests
	{
		/// <summary>As the file of the running IDE, which has no current view after that was closed.</summary>
		sealed class TestFile(string fileName) : SimpleOpenedFile(fileName)
		{
			public override void UnregisterView(IViewContent view)
			{
				base.UnregisterView(view);
				if (currentView == view) currentView = null;
			}
		}

		static void InFolder(Action<string, ICSharpCode.FormsDesigner.FormsDesignerViewContent> test)
		{
			AddInTestSupport.InitializeServices();
			var files = new Dictionary<string, OpenedFile>();
			SD.Services.AddService(typeof(IProjectService), FileChangeWatcherTests.Answering<IProjectService>.Create((_, _) => null));
			SD.Services.AddService(typeof(IFileService), FileChangeWatcherTests.Answering<IFileService>.Create((name, arguments) =>
				name != nameof(IFileService.GetOrCreateOpenedFile) ? null
					: files.TryGetValue(arguments[0]!.ToString()!, out var file) ? file : files[arguments[0]!.ToString()!] = new TestFile(arguments[0]!.ToString()!)));
			var folder = Directory.CreateTempSubdirectory("od-new-resx-").FullName;
			try {
				var view = new ICSharpCode.FormsDesigner.FormsDesignerViewContent(FileName.Create(Path.Combine(folder, "Form1.cs")));
				view.Resources = new ResourceStore(view);
				test(Path.Combine(folder, "Form1.resx"), view);
			} finally {
				SD.TearDownForUnitTests();
				Directory.Delete(folder, true);
			}
		}

		[Fact]
		public void ANewFile_StartsAsADocument_AndSavesThePicture() => InFolder((path, view) => {
			var file = view.Resources.GetOrCreateNeutralResource();
			Assert.True(view.Resources.TryGetBytes(file, out var empty));
			Assert.NotEmpty(empty);

			var picture = view.Resources.CreateImageEntry(file, "pictureBox1.Image", "System.Drawing.Bitmap, System.Drawing.Common",
				Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
			view.Resources.Restore(file, picture);
			using (var saved = File.Create(path))
				view.Resources.Save(file, saved);
			Assert.Contains("pictureBox1.Image", File.ReadAllText(path));
			Assert.Equal(0, view.Loads);
		});

		[Fact]
		public void AFileWithoutContent_IsSavedAsADocument() => InFolder((path, view) => {
			view.Resources.GetWriter(System.Globalization.CultureInfo.InvariantCulture);
			var file = view.Added[0];
			view.Resources.Load(file, new MemoryStream());
			using (var saved = File.Create(path))
				view.Resources.Save(file, saved);
			Assert.Equal("root", System.Xml.Linq.XDocument.Load(path).Root!.Name.LocalName);
		});

		[Fact]
		public void AnExistingFile_IsLoadedOnlyWhenItChanged() => InFolder((path, view) => {
			File.WriteAllText(path, "<root />");
			view.Resources.RegisterExistingNeutralResource();
			Assert.Equal(0, view.Loads);
			var file = view.Resources.GetOrCreateNeutralResource();
			Assert.True(view.Resources.IsUnchanged(file, File.ReadAllBytes(path)));
			Assert.False(view.Resources.IsUnchanged(file, "<root>new</root>"u8.ToArray()));
		});

		const string WrongType = "<root><data name=\"box.Image\" type=\"System.Drawing.Image, System.Drawing.Common\" mimetype=\"application/x-microsoft.net.object.bytearray.base64\"><value>"
			+ "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==</value></data></root>";

		/// <summary>The program cannot read a picture that an older version stored as an Image. The designer calls MarkResourceFilesAsDirty after
		/// each edit of the form.</summary>
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void AWrongPictureType_IsCorrectedWithTheFirstEdit_NotByOpening(bool isActive) => InFolder((path, view) => {
			File.WriteAllText(path, WrongType);
			view.Resources.RegisterExistingNeutralResource();
			var file = view.Added[0];
			if (!isActive) file.UnregisterView(view);
			Assert.Equal(isActive, file.CurrentView == view);
			Assert.True(view.Resources.TryGetBytes(file, out var shown));
			Assert.True(view.Resources.IsUnchanged(file, File.ReadAllBytes(path)));
			Assert.Contains("System.Drawing.Bitmap,", System.Text.Encoding.UTF8.GetString(shown));
			Assert.False(file.IsDirty);
			Assert.Equal(WrongType, File.ReadAllText(path));

			view.Resources.MarkResourceFilesAsDirty();
			Assert.True(file.IsDirty);
			var copy = path + ".copy";
			file.SaveCopyToDisk(FileName.Create(copy));
			Assert.Equal(WrongType.Replace("System.Drawing.Image,", "System.Drawing.Bitmap,"), File.ReadAllText(copy));
		});

		[Fact]
		public void ARightPictureType_IsNoChange() => InFolder((path, view) => {
			File.WriteAllText(path, WrongType.Replace("System.Drawing.Image,", "System.Drawing.Bitmap,"));
			view.Resources.RegisterExistingNeutralResource();
			Assert.True(view.Resources.TryGetBytes(view.Added[0], out _));
			view.Resources.MarkResourceFilesAsDirty();
			Assert.False(view.Added[0].IsDirty);
		});
	}
}
