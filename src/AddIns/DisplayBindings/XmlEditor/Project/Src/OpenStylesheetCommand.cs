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
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Documents;

namespace ICSharpCode.XmlEditor
{
	/// <summary>
	/// Opens the stylesheet associated with the active XML document. It is disabled while the active document has no
	/// stylesheet assigned.
	/// </summary>
	[Contribution]
	public sealed class OpenStylesheetCommand : Command
	{
		bool subscribed;

		public override CommandConfiguration CommandConfiguration => new("${res:ICSharpCode.XmlEditor.OpenXSLT}") {
			Placements = [XmlEditorExtension.XmlMenu],
			Order = 50,
		};

		public override Task InitializeAsync(CancellationToken cancellationToken)
			=> XmlEditorExtension.OnMainThread(() => {
				SD.Workbench.ActiveViewContentChanged += OnStateChanged;
				XmlView.StylesheetChanged += OnStateChanged;
				subscribed = true;
				UpdateState();
			});

		void OnStateChanged(object sender, EventArgs e) => UpdateState();

		void UpdateState()
		{
			XmlView xmlView = XmlView.ActiveXmlView;
			SetEnabledState(xmlView != null && xmlView.StylesheetFileName != null ? null : false);
		}

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string stylesheet = await SD.MainThread.InvokeAsync(() => XmlView.ActiveXmlView?.StylesheetFileName);
			if (stylesheet == null)
				return;
			try {
				await Extensibility.Documents().OpenDocumentAsync(stylesheet, cancellationToken);
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				AddInLog.Log.Error(ex.Message, ex);
				await Extensibility.Shell().ShowPromptAsync(ex.Message, PromptOptions.ErrorConfirm, cancellationToken);
			}
		}

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing && subscribed) {
				subscribed = false;
				XmlView.StylesheetChanged -= OnStateChanged;
				SD.MainThread.InvokeAsyncAndForget(() => SD.Workbench.ActiveViewContentChanged -= OnStateChanged);
			}
			base.Dispose(isDisposing);
		}
	}
}
