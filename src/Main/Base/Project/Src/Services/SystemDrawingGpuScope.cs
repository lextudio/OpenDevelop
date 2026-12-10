// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using ProGPU.Backend;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// Put this around System.Drawing work (scaling a bitmap, drawing through Graphics, creating a
	/// WinForms ToolboxItem) that runs on the UI thread. The first such call makes LibreWinForms
	/// create a GPU context of its own, and that context stays the thread's current one. LibreWPF
	/// creates the texture of a bitmap in the current context, so the main window, which draws with
	/// another context, then leaves out every bitmap shown afterwards, the WPF designer's rendered
	/// window among them. Disposing this makes the previous context current again.
	/// </summary>
	public static class SystemDrawingGpuScope
	{
		public static IDisposable Enter()
		{
			return new Scope(WgpuContext.Current);
		}

		sealed class Scope : IDisposable
		{
			readonly WgpuContext previous;

			public Scope(WgpuContext previous)
			{
				this.previous = previous;
			}

			public void Dispose()
			{
				WgpuContext.Current = previous;
			}
		}
	}
}
