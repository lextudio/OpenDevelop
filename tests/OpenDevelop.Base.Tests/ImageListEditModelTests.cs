using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class ImageListEditModelTests
{
	static readonly byte[] RedPixel = System.Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

	static DesignerImageListEntry Image(string key, params byte[] png) => new() { Key = key, Png = png.Length == 0 ? RedPixel : png };

	[Fact]
	public void ReadAsPngPassesAPngFileThroughUnchanged()
	{
		var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-readaspng-" + System.Guid.NewGuid().ToString("N") + ".png");
		System.IO.File.WriteAllBytes(path, RedPixel);
		try {
			Assert.Equal(RedPixel, ImageListEditing.ReadAsPng(path));
		} finally {
			System.IO.File.Delete(path);
		}
		Assert.Null(ImageListEditing.ReadAsPng(path));
	}

	[Fact]
	public void StartsFromTheHostsImagesAndReadsTheSize()
	{
		var model = new ImageListEditModel(new[] { Image("a.png"), Image("") }, "24,32", "Depth8Bit");
		Assert.Equal(new[] { "a.png", "" }, model.Entries.Select(entry => entry.Key));
		Assert.Equal((24, 32, "Depth8Bit"), (model.Width, model.Height, model.ColorDepth));
		Assert.False(model.IsChanged);
		Assert.Equal((16, 16), (new ImageListEditModel(null, "garbage").Width, new ImageListEditModel(null, "").Height));
	}

	[Fact]
	public void AddKeepsKeysUniqueAndIgnoresEmptyPixels()
	{
		var model = new ImageListEditModel(new[] { Image("icon.png") });
		Assert.Equal(1, model.Add("icon.png", RedPixel));
		Assert.Equal(2, model.Add("icon.png", RedPixel));
		Assert.Equal(3, model.Add("", RedPixel));
		Assert.Equal(4, model.Add("", RedPixel));          // unnamed images never clash
		Assert.Equal(new[] { "icon.png", "icon (2).png", "icon (3).png", "", "" }, model.Entries.Select(entry => entry.Key));
		Assert.Equal(-1, model.Add("x.png", System.Array.Empty<byte>()));
		Assert.True(model.IsChanged);
	}

	[Fact]
	public void RenameRefusesADuplicateAndRemoveAndMoveStayInRange()
	{
		var model = new ImageListEditModel(new[] { Image("a"), Image("b"), Image("c") });
		Assert.False(model.Rename(0, "b"));
		Assert.True(model.Rename(0, "a"));              // renaming to its own key is fine
		Assert.True(model.Rename(0, ""));
		Assert.False(model.Rename(5, "z"));

		Assert.False(model.MoveUp(0));
		Assert.False(model.MoveDown(2));
		Assert.True(model.MoveDown(0));
		Assert.Equal(new[] { "b", "", "c" }, model.Entries.Select(entry => entry.Key));
		Assert.True(model.Remove(1));
		Assert.False(model.Remove(5));
		Assert.Equal(new[] { "b", "c" }, model.ToEntries().Select(entry => entry.Key));
	}

	[Fact]
	public void ChangeDetectionSeesPixelsKeysAndOrderButNotNoOps()
	{
		var other = System.Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
		var model = new ImageListEditModel(new[] { Image("a"), Image("b", other) });
		Assert.True(model.MoveDown(0));
		Assert.True(model.IsChanged);
		Assert.True(model.MoveUp(1));
		Assert.False(model.IsChanged);               // back to the start

		Assert.True(model.Rename(0, "a"));
		Assert.False(model.IsChanged);
		Assert.True(model.Rename(0, "A"));
		Assert.True(model.IsChanged);
	}

	[Fact]
	public void ScriptsReachTheSameOperationsAndRejectBadSteps()
	{
		var model = new ImageListEditModel(new[] { Image("a"), Image("b"), Image("c") });
		Assert.True(ImageListEditing.ApplyScript(model, "rename:0:first;down:0;remove:2"));
		Assert.Equal(new[] { "b", "first" }, model.Entries.Select(entry => entry.Key));
		Assert.False(ImageListEditing.ApplyScript(model, "cancel"));
		Assert.Throws<System.ArgumentException>(() => ImageListEditing.ApplyScript(model, "bogus:1"));
		Assert.Throws<System.ArgumentException>(() => ImageListEditing.ApplyScript(model, "remove:9"));
		Assert.Throws<System.ArgumentException>(() => ImageListEditing.ApplyScript(model, "add:/no/such/file.png"));
	}

	[Fact]
	public void ScriptsEditImageSizeAndColorDepthInTheSameTransaction()
	{
		var model = new ImageListEditModel(new[] { Image("a") }, "16,16", "Depth32Bit");
		Assert.True(ImageListEditing.ApplyScript(model, "size:24x32;depth:Depth8Bit"));
		Assert.True(model.IsChanged);
		Assert.Equal((24, 32, "Depth8Bit"), (model.Width, model.Height, model.ColorDepth));
		Assert.False(model.SetImageSize(0, 32));
		Assert.False(model.SetColorDepth("Depth3Bit"));
		Assert.Throws<System.ArgumentException>(() => ImageListEditing.ApplyScript(model, "size:24x0"));
	}

	/// <summary>The second edit is asked for from the same row while the design host still works on the first one.</summary>
	[Fact]
	public async Task AnEditDuringAnotherStartsFromTheListThatOneLeaves()
	{
		var host = new SlowHost(Image("a"));
		var row = new ImageListRow(host.Current);
		System.Exception? error = null;
		try {
			ImageListEditing.TestEdit = model => model.Add("b", RedPixel) >= 0;
			var first = ImageListEditing.EditAsync(host, row, null, exception => error = exception);
			Assert.Equal(1, host.Asked);

			string[]? start = null;
			ImageListEditing.TestEdit = model => {
				start = model.Entries.Select(entry => entry.Key).ToArray();
				return model.Add("c", RedPixel) >= 0;
			};
			var second = ImageListEditing.EditAsync(host, row, null, exception => error = exception);
			Assert.Null(start);

			host.Answer.SetResult();
			await first;
			await second;
			Assert.Null(error);
			Assert.Null(ImageListEditing.TestException);
			Assert.Equal(new[] { "a", "b" }, start);
			Assert.Equal(new[] { "a", "b", "c" }, host.Current.Images.Select(image => image.Key));
		} finally {
			ImageListEditing.TestEdit = null;
			ImageListEditing.TestException = null;
		}
	}

	sealed record ImageList(IReadOnlyList<DesignerImageListEntry> Images) : IImageListProperty
	{
		public string ImageSize => "16,16";
		public string ColorDepth => "Depth32Bit";
	}

	/// <summary>Applies a list only when <see cref="Answer"/> is there, as a design host does.</summary>
	sealed class SlowHost(params DesignerImageListEntry[] images) : IImageListEditorHost
	{
		public IImageListProperty Current { get; private set; } = new ImageList(images);
		public TaskCompletionSource Answer { get; } = new();
		public int Asked { get; private set; }

		public Task<IImageListProperty?> GetCurrentImageListAsync(string propertyName) => Task.FromResult<IImageListProperty?>(Current);

		public async Task SetImageListAsync(string propertyName, IReadOnlyList<DesignerImageListEntry> images, string imageSize, string colorDepth)
		{
			Asked++;
			await Answer.Task;
			Current = new ImageList(images);
		}
	}

	/// <summary>The Properties pad's row, which keeps the list it was made with.</summary>
	sealed class ImageListRow(IImageListProperty list) : PropertyDescriptor("Images", null), IImageListProperty
	{
		public IReadOnlyList<DesignerImageListEntry> Images => list.Images;
		public string ImageSize => list.ImageSize;
		string IImageListProperty.ColorDepth => list.ColorDepth;
		public override System.Type ComponentType => typeof(object);
		public override bool IsReadOnly => true;
		public override System.Type PropertyType => typeof(object);
		public override bool CanResetValue(object component) => false;
		public override object? GetValue(object? component) => null;
		public override void ResetValue(object component) { }
		public override void SetValue(object? component, object? value) { }
		public override bool ShouldSerializeValue(object component) => false;
	}
}
