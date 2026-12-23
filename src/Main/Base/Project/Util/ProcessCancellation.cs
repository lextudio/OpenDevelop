// Copyright (c) 2026 LeXtudio Inc.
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
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>Waiting for a child process that must not outlive the wait.</summary>
	static class ProcessCancellation
	{
		// Output that a process outside the killed tree still holds open must not keep a cancelled operation waiting.
		static readonly TimeSpan endTimeout = TimeSpan.FromSeconds(10);

		/// <summary>
		/// As <see cref="Process.WaitForExitAsync(CancellationToken)"/>, which on cancellation only stops waiting: this also ends the
		/// process and its children, and waits for that before it throws. Otherwise a cancelled build goes on writing the files that
		/// the next one writes.
		/// </summary>
		/// <exception cref="OperationCanceledException">The wait was cancelled.</exception>
		public static async Task WaitForExitOrKillAsync(this Process process, CancellationToken cancellationToken)
		{
			try {
				await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
			} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
				try {
					process.Kill(entireProcessTree: true);
				} catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) {
					// It ended meanwhile, or a part of the tree could not be ended; the wait below is limited.
				}
				try {
					await process.WaitForExitAsync().WaitAsync(endTimeout).ConfigureAwait(false);
				} catch (TimeoutException) {
				}
				throw;
			}
		}
	}
}
