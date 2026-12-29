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
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Parser;
using TextLocation = ICSharpCode.AvalonEdit.Document.TextLocation;

namespace ICSharpCode.SharpDevelop.Editor
{
	public class ToolTipRequestEventArgs : EventArgs
	{
		/// <summary>
		/// Gets whether the tool tip request was handled.
		/// </summary>
		public bool Handled { get; set; }
		
		/// <summary>
		/// Gets the editor causing the request.
		/// </summary>
		public ITextEditor Editor { get; private set; }
		
		/// <summary>
		/// Gets whether the mouse was inside the document bounds.
		/// </summary>
		public bool InDocument { get; set; }
		
		/// <summary>
		/// The mouse position, in document coordinates.
		/// </summary>
		public TextLocation LogicalPosition { get; set; }
		
		/// <summary>
		/// Gets/Sets the content to show as a tooltip.
		/// </summary>
		public object ContentToShow { get; set; }
		
		bool resolveResultInitialized;
		ResolveResult resolveResult;
		
		/// <summary>
		/// The resolve result at the mouse position.
		/// </summary>
		public ResolveResult ResolveResult {
			get {
				if (!resolveResultInitialized) {
					if (InDocument)
						resolveResult = SD.ParserService.Resolve(this.Editor, this.LogicalPosition);
					resolveResultInitialized = true;
				}
				return resolveResult;
			}
		}
		
		readonly List<Func<CancellationToken, Task<object>>> asyncContent = new List<Func<CancellationToken, Task<object>>>();

		/// <summary>
		/// What <see cref="AddAsyncContent"/> added.
		/// </summary>
		public IReadOnlyList<Func<CancellationToken, Task<object>>> AsyncContent {
			get { return asyncContent; }
		}

		/// <summary>
		/// Adds content that takes time to get. When no provider sets a tooltip, the editor asks these in order, on the main
		/// thread, and shows the first that is not null if the mouse has not moved on; the token is canceled when it has.
		/// </summary>
		public void AddAsyncContent(Func<CancellationToken, Task<object>> getContent)
		{
			if (getContent == null)
				throw new ArgumentNullException(nameof(getContent));
			asyncContent.Add(getContent);
		}

		/// <summary>
		/// Sets content that takes time to get and goes before that of all other providers, also before a tooltip that is there at once.
		/// They are asked too: theirs is shown when this one turns out to be null.
		/// </summary>
		public void SetAsyncToolTip(Func<CancellationToken, Task<object>> getContent)
		{
			if (getContent == null)
				throw new ArgumentNullException(nameof(getContent));
			this.AsyncContentFirst = true;
			asyncContent.Insert(0, getContent);
		}

		/// <summary>
		/// Whether <see cref="AsyncContent"/> goes before <see cref="ContentToShow"/>, see <see cref="SetAsyncToolTip"/>.
		/// </summary>
		public bool AsyncContentFirst { get; private set; }

		/// <summary>
		/// Sets the tooltip to be shown.
		/// </summary>
		public void SetToolTip(object content)
		{
			if (content == null)
				throw new ArgumentNullException("content");
			this.Handled = true;
			this.ContentToShow = content;
		}
		
		public ToolTipRequestEventArgs(ITextEditor editor)
		{
			if (editor == null)
				throw new ArgumentNullException("editor");
			this.Editor = editor;
			this.InDocument = true;
		}
	}
}
