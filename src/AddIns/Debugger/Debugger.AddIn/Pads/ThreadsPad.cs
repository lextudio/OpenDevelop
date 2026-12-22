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
using System.Threading;
using System.Threading.Tasks;

using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The threads of the debugged process.</summary>
	[Contribution]
	public sealed class ThreadsPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.Threads}", "PadIcons.Threads");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => ThreadsPadViewModel.Instance.Control, cancellationToken);
	}

	public class ThreadItem
	{
		public DapThreadInfo Thread { get; private set; }
		public int ID { get; private set; }
		public string Name { get; private set; }

		// DAP has no standard equivalent of ICorDebug's thread priority, so the "Priority" column is left blank. Known gap.
		public string Priority { get { return string.Empty; } }
		public bool IsFrozen { get; }
		public string Frozen => IsFrozen ? StringParser.Parse("${res:Global.Yes}") : string.Empty;

		readonly Action<ThreadItem, bool> flagChanged;
		bool isFlagged;

		/// <summary>Whether the user flagged the thread, to find it again; the Flag column's check box.</summary>
		public bool IsFlagged {
			get => isFlagged;
			set {
				if (isFlagged == value)
					return;
				isFlagged = value;
				flagChanged?.Invoke(this, value);
			}
		}

		public ThreadItem(DapThreadInfo thread, bool isFrozen, bool isFlagged = false, Action<ThreadItem, bool> flagChanged = null)
		{
			this.IsFrozen = isFrozen;
			this.isFlagged = isFlagged;
			this.flagChanged = flagChanged;
			this.Thread = thread;
			this.ID = thread.Id;
			this.Name = thread.Name;
		}
	}
}
