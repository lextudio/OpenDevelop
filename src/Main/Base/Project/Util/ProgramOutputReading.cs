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
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// Reading all that a program prints, as UTF-8. It must have been started with <see cref="ProgramOutput.Separate"/>. Both streams are
	/// read at the same time: a program blocks once the pipe that nobody reads is full.
	/// </summary>
	static class ProgramOutputReading
	{
		// Output that a process outside the killed tree still holds open must not keep a cancelled operation waiting.
		static readonly TimeSpan endTimeout = TimeSpan.FromSeconds(10);

		/// <summary>
		/// Reports each line when the program prints it, on a pool thread and possibly for both streams at once, and returns the exit code
		/// after the last line. On cancellation it ends the program and its children, and waits for that before it throws. Otherwise a
		/// cancelled build goes on writing the files that the next one writes.
		/// </summary>
		/// <exception cref="OperationCanceledException">The wait was cancelled.</exception>
		public static async Task<int> ReadLinesAsync(this IProgramProcess program, Action<string> output, Action<string> error, CancellationToken cancellationToken)
		{
			// Task.Run: lines that are there already would otherwise be reported on the caller's thread.
			var ended = Task.WhenAll(
				Task.Run(() => ReadAsync(program, program.StandardOutput, output)),
				Task.Run(() => ReadAsync(program, program.StandardError, error)),
				program.Exit);
			try {
				await ended.WaitAsync(cancellationToken).ConfigureAwait(false);
			} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
				EndTree(program);
				// Nothing it still reports, a failure included, matters to a cancelled operation.
				await Task.WhenAny(ended, Task.Delay(endTimeout, CancellationToken.None)).ConfigureAwait(false);
				_ = ended.ContinueWith(task => task.Exception, CancellationToken.None,
					TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
				throw;
			}
			return await program.Exit.ConfigureAwait(false);
		}

		/// <summary>
		/// <see cref="ReadLinesAsync"/> for lines that are shown: reports them while the program runs, a few times a second, one after the
		/// other in the caller's context. Reporting build output straight from the reading threads, a few hundred lines at a time, hung the
		/// IDE: the UI thread blocked for good on a lock in Visual.GetDpi.
		/// </summary>
		/// <exception cref="OperationCanceledException">The wait was cancelled.</exception>
		public static async Task<int> ReadLinesInBatchesAsync(this IProgramProcess program, Action<string> output, Action<string> error, CancellationToken cancellationToken)
		{
			var pending = new ConcurrentQueue<(string Line, Action<string> Report)>();
			void Drain()
			{
				// Only what is there now: a program that prints faster than this reports must not keep the caller's thread.
				for (int count = pending.Count; count > 0 && pending.TryDequeue(out var item); count--)
					item.Report(item.Line);
			}
			var ended = program.ReadLinesAsync(line => pending.Enqueue((line, output)), line => pending.Enqueue((line, error)), cancellationToken);
			// No token for the delay: a cancelled one ends at once, and this would spin until the process has ended.
			while (await Task.WhenAny(ended, Task.Delay(200)) != ended)
				Drain();
			int exitCode = await ended;
			Drain();
			return exitCode;
		}

		static async Task ReadAsync(IProgramProcess program, Stream stream, Action<string> report)
		{
			try {
				using var reader = new StreamReader(stream, Encoding.UTF8);
				while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
					report(line);
			} catch {
				// Nobody reads this stream any more, so the program could block on it for good.
				EndTree(program);
				throw;
			}
		}

		/// <summary>
		/// Blocks until the program has ended and all it printed is read. When that takes longer than the timeout, ends the program and its
		/// children and returns false.
		/// </summary>
		public static bool TryReadToEnd(this IProgramProcess program, int millisecondsTimeout, out string output, out string error)
		{
			// One deadline covers both waits. Once both streams have ended the program has all but exited, so the second normally
			// returns at once.
			var deadline = System.Diagnostics.Stopwatch.StartNew();
			var outputTask = new StreamReader(program.StandardOutput, Encoding.UTF8).ReadToEndAsync();
			var errorTask = new StreamReader(program.StandardError, Encoding.UTF8).ReadToEndAsync();
			if (!Task.WaitAll(new Task[] { outputTask, errorTask }, millisecondsTimeout)
				|| !program.WaitForExit((int)Math.Max(0, millisecondsTimeout - deadline.ElapsedMilliseconds))) {
				EndTree(program);
				output = error = null;
				return false;
			}
			output = outputTask.Result;
			error = errorTask.Result;
			return true;
		}

		static void EndTree(IProgramProcess program)
		{
			try {
				program.Kill(entireProcessTree: true);
			} catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) {
				// It ended meanwhile, or a part of the tree could not be ended.
			}
		}
	}
}
