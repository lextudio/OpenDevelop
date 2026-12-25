// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The frames of the current thread.</summary>
	[Contribution]
	public sealed class CallStackPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.CallStack}", "PadIcons.CallStack");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => CallStackPadViewModel.Instance.Control, cancellationToken);
	}

	public class CallStackItem
	{
		public ICSharpCode.SharpDevelop.Debugging.ExternalStackFrame ExternalFrame { get; set; }
		public DapStackFrameInfo Frame { get; set; }
		public ImageSource ImageSource { get; set; }
		public string Name { get; set; }
		public bool HasSymbols { get; set; }

		/// <summary>
		/// The frames the pad lists. Without external code there are two exceptions: the innermost frame when its source is known, as at a
		/// breakpoint in decompiled code (it stays when a caller is chosen, so that there is a way back), and the frame the pads are about.
		/// </summary>
		public static IEnumerable<DapStackFrameInfo> FramesToList(IReadOnlyList<DapStackFrameInfo> frames, bool showExternalCode, int? currentFrameId)
			=> frames.Where((frame, index) => showExternalCode || !frame.IsExternalCode
				|| (index == 0 && !string.IsNullOrEmpty(frame.FilePath)) || frame.Id == currentFrameId);
	}
}
