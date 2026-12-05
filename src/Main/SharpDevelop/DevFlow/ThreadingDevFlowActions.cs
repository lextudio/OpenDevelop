// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

using System;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ICSharpCode.Core;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using Microsoft.VisualStudio.Threading;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	/// <summary>
	/// Probes the host's JoinableTaskContext (doc/technotes/extensibility-v2-design.md, phase 0) on the real
	/// dispatcher. Runs on the UI thread, which is the point: a synchronous JoinableTaskFactory.Run there waits for
	/// work that must itself come back to the UI thread. With plain Dispatcher.InvokeAsync this deadlocks the IDE;
	/// a caller sees that as this action never returning.
	/// </summary>
	[DevFlowUIThread]
	public static class ThreadingDevFlowActions
	{
		[DevFlowAction("od.threading.jtf-run-probe", Description = "On the UI thread, JoinableTaskFactory.Run work that hops to the thread pool and back to the UI thread through SD.MainThread.InvokeAsync (no priority, Normal, Normal with a token) and, when fileName is given, SD.FileService.GetFileContentAsync. Returns the results; a deadlock shows as no response")]
		public static string JoinableTaskRunProbe(string fileName = null)
		{
			var stopwatch = Stopwatch.StartNew();
			bool startedOnMainThread = SD.MainThread.CheckAccess();
			var factory = SD.JoinableTaskFactory;
			var result = factory.Run(async () => {
				await TaskScheduler.Default;
				bool leftMainThread = !SD.MainThread.CheckAccess();
				bool a = await SD.MainThread.InvokeAsync(() => SD.MainThread.CheckAccess());
				bool b = await SD.MainThread.InvokeAsync(() => SD.MainThread.CheckAccess(), DispatcherPriority.Normal);
				bool c = await SD.MainThread.InvokeAsync(() => SD.MainThread.CheckAccess(), DispatcherPriority.Normal, CancellationToken.None);
				int? contentLength = null;
				if (!string.IsNullOrEmpty(fileName))
					contentLength = (await SD.FileService.GetFileContentAsync(FileName.Create(fileName))).TextLength;
				return (leftMainThread, a, b, c, contentLength);
			});
			return JsonSerializer.Serialize(new {
				success = true,
				startedOnMainThread,
				leftMainThread = result.leftMainThread,
				invokeAsyncRanOnMainThread = result.a,
				invokeAsyncNormalRanOnMainThread = result.b,
				invokeAsyncNormalTokenRanOnMainThread = result.c,
				fileContentLength = result.contentLength,
				elapsedMs = stopwatch.ElapsedMilliseconds
			});
		}
	}
}
