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
using System.IO;
using System.Linq;

using Debugger.AddIn.Service.Dap;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>A thread and its frames, the innermost first.</summary>
	public sealed record ThreadStack(DapThreadInfo Thread, IReadOnlyList<DapStackFrameInfo> Frames);

	/// <summary>A line of a <see cref="ParallelStackNode"/>: a method, or a run of hidden external frames, that all its threads are in.</summary>
	public sealed class ParallelStackFrame
	{
		readonly IReadOnlyDictionary<int, DapStackFrameInfo> frames;

		public string Text { get; }

		/// <summary>The line hides external code.</summary>
		public bool IsExternalCode { get; }

		internal ParallelStackFrame(string text, bool isExternalCode, IReadOnlyDictionary<int, DapStackFrameInfo> frames)
		{
			Text = text;
			IsExternalCode = isExternalCode;
			this.frames = frames;
		}

		/// <summary>The thread's own frame of this line; null when the thread is not in it.</summary>
		public DapStackFrameInfo FrameOf(int threadId) => frames.TryGetValue(threadId, out var frame) ? frame : null;

		/// <summary>Every thread's frame of this line.</summary>
		public IEnumerable<DapStackFrameInfo> Frames => frames.Values;
	}

	/// <summary>
	/// A box of the Parallel Stacks window: the calls a group of threads has in common. Where their stacks part, each group goes on in
	/// one of <see cref="Children"/>.
	/// </summary>
	public sealed class ParallelStackNode
	{
		public IReadOnlyList<DapThreadInfo> Threads { get; }
		/// <summary>The innermost call first.</summary>
		public IReadOnlyList<ParallelStackFrame> Frames { get; }
		public IReadOnlyList<ParallelStackNode> Children { get; }

		ParallelStackNode(IReadOnlyList<DapThreadInfo> threads, IReadOnlyList<ParallelStackFrame> frames, IReadOnlyList<ParallelStackNode> children)
		{
			Threads = threads;
			Frames = frames;
			Children = children;
		}

		sealed record Entry(string Key, string Text, bool IsExternalCode, DapStackFrameInfo Frame);
		sealed record Stack(DapThreadInfo Thread, IReadOnlyList<Entry> Entries);

		/// <summary>
		/// Merges the stacks from their outermost call on. Unless <paramref name="showExternalCode"/>, neighbouring external frames are one
		/// line, <paramref name="externalCodeText"/>.
		/// </summary>
		public static IReadOnlyList<ParallelStackNode> Build(IEnumerable<ThreadStack> stacks, bool showExternalCode, string externalCodeText)
			=> Split(stacks.Where(s => s.Frames.Count > 0).Select(s => new Stack(s.Thread, Entries(s.Frames, showExternalCode, externalCodeText))), 0);

		static IReadOnlyList<Entry> Entries(IReadOnlyList<DapStackFrameInfo> frames, bool showExternalCode, string externalCodeText)
		{
			var entries = new List<Entry>();
			for (int i = frames.Count - 1; i >= 0; i--) {
				var frame = frames[i];
				if (!showExternalCode && frame.IsExternalCode) {
					// The innermost frame of the run stands for it.
					if (entries.Count > 0 && entries[^1].IsExternalCode)
						entries.RemoveAt(entries.Count - 1);
					entries.Add(new Entry(string.Empty, externalCodeText, true, frame));
				} else {
					// Threads at different lines of a method are in the same call; its file tells methods of the same name apart.
					entries.Add(new Entry(frame.Name + "\n" + frame.FilePath, frame.Name, false, frame));
				}
			}
			return entries;
		}

		/// <summary>The threads that go on after <paramref name="start"/> calls, one node for each different next call.</summary>
		static IReadOnlyList<ParallelStackNode> Split(IEnumerable<Stack> stacks, int start)
			=> stacks.Where(s => s.Entries.Count > start).GroupBy(s => s.Entries[start].Key).Select(g => Merge(g.ToList(), start)).ToList();

		static ParallelStackNode Merge(List<Stack> stacks, int start)
		{
			int end = start + 1;
			while (stacks.All(s => s.Entries.Count > end && s.Entries[end].Key == stacks[0].Entries[end].Key))
				end++;
			var frames = new List<ParallelStackFrame>();
			for (int i = end - 1; i >= start; i--) {
				var entry = stacks[0].Entries[i];
				frames.Add(new ParallelStackFrame(entry.Text, entry.IsExternalCode, stacks.ToDictionary(s => s.Thread.Id, s => s.Entries[i].Frame)));
			}
			return new ParallelStackNode(stacks.Select(s => s.Thread).ToList(), frames, Split(stacks, end));
		}

		/// <summary>Where <paramref name="frame"/> stopped, such as "Program.cs:12"; null without source.</summary>
		internal static string Location(DapStackFrameInfo frame)
			=> string.IsNullOrEmpty(frame?.FilePath) || frame.Line <= 0 ? null : Path.GetFileName(frame.FilePath) + ":" + frame.Line;
	}
}
