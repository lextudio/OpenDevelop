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
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.XmlEditor
{
	/// <summary>
	/// A command of the XML tree view's context menus. It is enabled while the active view's tree view
	/// (<see cref="XmlTreeViewContainerControl.Current"/>, the only one whose menu can open) has what it acts on, and
	/// runs on the tree view the menu was opened on (the menu's caller).
	/// </summary>
	public abstract class XmlTreeViewCommand : Command
	{
		public override Task InitializeAsync(CancellationToken cancellationToken)
			=> XmlEditorExtension.OnMainThread(() => {
				XmlTreeViewContainerControl.CommandStateChanged += TreeStateChanged;
				SD.Workbench.ActiveViewContentChanged += ActiveViewContentChanged;
				UpdateState();
			});

		void TreeStateChanged(XmlTreeViewContainerControl view)
		{
			if (view == XmlTreeViewContainerControl.Current)
				UpdateState();
		}

		void ActiveViewContentChanged(object sender, EventArgs e) => UpdateState();

		void UpdateState()
		{
			XmlTreeViewContainerControl view = XmlTreeViewContainerControl.Current;
			SetEnabledState(view != null && IsEnabledFor(view));
		}

		/// <summary>Whether the command acts on what <paramref name="view"/> has selected; true by default.</summary>
		protected virtual bool IsEnabledFor(XmlTreeViewContainerControl view) => true;

		/// <summary>Runs the command on <paramref name="view"/>, on the main thread.</summary>
		protected abstract void Run(XmlTreeViewContainerControl view);

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var caller = SDExtensibilityHost.CallerOf(context) as XmlTreeViewContainerControl;
			return XmlEditorExtension.OnMainThread(() => {
				XmlTreeViewContainerControl view = caller ?? XmlTreeViewContainerControl.Current;
				if (view != null && IsEnabledFor(view))
					Run(view);
			});
		}

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing) {
				XmlTreeViewContainerControl.CommandStateChanged -= TreeStateChanged;
				if (SD.Workbench is { } workbench) // gone when the IDE shuts down
					workbench.ActiveViewContentChanged -= ActiveViewContentChanged;
			}
			base.Dispose(isDisposing);
		}
	}
}
