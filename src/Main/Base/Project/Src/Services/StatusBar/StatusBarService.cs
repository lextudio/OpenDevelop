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
using System.Diagnostics;
using System.Threading;
using System.Windows;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Gui
{
	[SDService("SD.StatusBar")]
	public interface IStatusBarService
	{
		//bool Visible { get; set; }
		
		/// <summary>
		/// Sets the caret position shown in the status bar.
		/// </summary>
		/// <param name="x">column number</param>
		/// <param name="y">line number</param>
		/// <param name="charOffset">character number</param>
		void SetCaretPosition(int x, int y, int charOffset);

		/// <summary>
		/// Sets whether the status bar shows that typed text is inserted or that it overwrites the text after the caret.
		/// </summary>
		void SetInsertMode(bool insertMode);
		
		/// <summary>
		/// Sets the selection length in the status bar.
		/// </summary>
		/// <param name="length">selection length</param>
		void SetSelectionSingle(int length);
		
		/// <summary>
		/// Sets rect selection size in the status bar.
		/// </summary>
		/// <param name="rows">vertical size of selecion</param>
		/// <param name="cols">horizontal size of selection</param>
		void SetSelectionMulti(int rows, int cols);
		
		/// <summary>
		/// Sets the message shown in the left-most pane in the status bar.
		/// </summary>
		/// <param name="message">The message text.</param>
		/// <param name="highlighted">Whether to highlight the text</param>
		/// <param name="icon">Icon to show next to the text</param>
		/// <param name="actionText">Optional text for an action button displayed next to the message.</param>
		/// <param name="action">Action run when the optional action button is clicked.</param>
		void SetMessage(string message, bool highlighted = false, IImage icon = null,
			string actionText = null, Action action = null);

		/// <summary>Shows a message that is made again after a change of the language, for one with counts or names in it.</summary>
		void SetLocalizedMessage(Func<string> message) => SetMessage(message());

		/// <summary>The text last set with <see cref="SetMessage"/>, as shown; null when the service does not keep it. Lets a component take down its own message
		/// without clearing one another component has put there since.</summary>
		string CurrentMessage => null;
		
		/// <summary>
		/// Creates a new <see cref="IProgressMonitor"/> that can be used to report
		/// progress to the status bar.
		/// </summary>
		/// <param name="cancellationToken">Cancellation token to use for
		/// <see cref="IProgressMonitor.CancellationToken"/></param>
		/// <returns>The new IProgressMonitor instance. This return value must be disposed
		/// once the background task has completed.</returns>
		IProgressMonitor CreateProgressMonitor(CancellationToken cancellationToken = default(CancellationToken));

		/// <summary>
		/// Creates a new <see cref="IProgressMonitor"/> that reports progress to the status bar and
		/// additionally lets the user cancel the operation from there (the status bar shows a cancel
		/// button for as long as the monitor lives). Handing over the source rather than just its
		/// token is what makes this possible: a token alone only lets the UI observe cancellation.
		/// </summary>
		/// <param name="cancellationTokenSource">The source the operation itself observes; cancelled
		/// when the user asks to cancel.</param>
		/// <returns>The new IProgressMonitor instance. This return value must be disposed
		/// once the background task has completed.</returns>
		IProgressMonitor CreateCancellableProgressMonitor(CancellationTokenSource cancellationTokenSource);
		
		/// <summary>
		/// Shows progress for the specified ProgressCollector in the status bar.
		/// </summary>
		void AddProgress(ProgressCollector progress);
	}
}
