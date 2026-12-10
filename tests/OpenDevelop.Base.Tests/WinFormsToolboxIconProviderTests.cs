// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System.Reflection;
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
		_ = WinFormsToolboxIconProvider.GetImageSource("System.Windows.Forms.ToolStripButton");

		Assert.Same(before, WgpuContext.Current);
	}
}
