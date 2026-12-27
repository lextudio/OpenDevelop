// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Media.Imaging;
using ICSharpCode.SharpDevelop.Gui;
using ProGPU.Backend;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class WinFormsToolboxIconProviderTests
{
	/// <summary>Issue #52: the first icon makes System.Drawing create a GPU context. When that context
	/// stayed current on the UI thread, LibreWPF created later bitmaps in it, and the window, which
	/// draws with its own context, left them out: the design view showed an empty window.</summary>
	[Fact]
	public void ReadingAnIconKeepsTheThreadsGpuContext()
	{
		var before = WgpuContext.Current;

		// The icon provider reads an already loaded WinForms assembly, as in the IDE.
		// This icon is larger than 16x16, and scaling it is what uses the GPU.
		Assert.NotNull(Assembly.Load("System.Windows.Forms").GetManifestResourceInfo("System.Windows.Forms.ToolStripButton"));
		_ = WinFormsToolboxIconProvider.GetIcon("System.Windows.Forms.ToolStripButton");

		Assert.Same(before, WgpuContext.Current);
	}

	/// <summary>The icons of the Toolbox are read without System.Drawing, whose GPU device the first form had to wait for.</summary>
	[Theory]
	[InlineData("System.Windows.Forms.Button")]
	[InlineData("System.Windows.Forms.DataGridView")]
	[InlineData("System.Data.DataSet")]
	[InlineData("System.Drawing.Printing.PrintDocument")]
	public void TheImageOfAnIcon_HasThePixelsOfItsBitmap(string type)
	{
		Assembly.Load("System.Windows.Forms");
		var bitmap = WinFormsToolboxIconProvider.GetIcon(type);
		var image = Assert.IsAssignableFrom<BitmapSource>(WinFormsToolboxIconProvider.GetImageSource(type));
		Assert.True(image.IsFrozen);
		Assert.Equal((16, 16), (image.PixelWidth, image.PixelHeight));
		var pixels = new int[16 * 16];
		image.CopyPixels(pixels, 16 * 4, 0);
		Assert.Contains(pixels, pixel => (pixel >>> 24) == 0);
		Assert.Contains(pixels, pixel => (pixel >>> 24) == 255);
		for (var i = 0; i < pixels.Length; i++) {
			var expected = bitmap.GetPixel(i % 16, i / 16);
			Assert.Equal(expected.A == 0 ? 0 : expected.ToArgb(), (pixels[i] >>> 24) == 0 ? 0 : pixels[i]);
		}
	}

	[Fact]
	public void AnIconWithSeveralPictures_IsShownAtSixteenPixels()
	{
		Assembly.Load("System.Windows.Forms");
		var image = Assert.IsAssignableFrom<BitmapSource>(WinFormsToolboxIconProvider.GetImageSource("System.Windows.Forms.ToolStripButton"));
		Assert.Equal((16, 16), (image.PixelWidth, image.PixelHeight));
		Assert.Null(WinFormsToolboxIconProvider.GetImageSource("System.Windows.Forms.NoSuchControl"));
	}

	[Fact]
	public void TheResourcesOfAnAssembly_AreReadWithoutLoadingIt()
	{
		var assembly = Assembly.Load("System.Windows.Forms");
		var resources = WinFormsToolboxIconProvider.ReadResources(assembly.Location);
		Assert.Equal(assembly.GetManifestResourceNames().Order(), resources.Keys.Order());
		using var stream = new MemoryStream();
		assembly.GetManifestResourceStream("System.Windows.Forms.Button")!.CopyTo(stream);
		Assert.Equal(stream.ToArray(), resources["System.Windows.Forms.Button"]);
	}
}
