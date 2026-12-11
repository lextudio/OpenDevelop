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

using System.Threading;
using System.Threading.Tasks;

using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The modules the debugged process loaded.</summary>
	[Contribution]
	public sealed class LoadedModulesPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.Modules}", "PadIcons.LoadedModules");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => LoadedModulesPadViewModel.Instance.Control, cancellationToken);
	}

	public class ModuleItem : ICSharpCode.SharpDevelop.Extensibility.ISelectedPathSource
	{
		public string Name { get; private set; }
		public string Address { get { return string.Empty; } }
		public string Path { get; private set; }
		// The module's file is what extension commands in its context menu act on.
		string ICSharpCode.SharpDevelop.Extensibility.ISelectedPathSource.SelectedPath => Path;
		public string Order { get { return string.Empty; } }
		public string Symbols { get; private set; }

		// DAP's "modules" request gives id/name/path/symbolStatus. Base address and load order
		// (ICorDebug-specific) are not available, so those columns render blank.
		public ModuleItem(DapModuleInfo module)
		{
			this.Name = module.Name;
			this.Path = module.Path;
			this.Symbols = module.SymbolStatus;
		}
	}
}
