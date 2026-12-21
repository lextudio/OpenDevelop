// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using Debugger.AddIn.TreeModel;
using ICSharpCode.SharpDevelop.Services;

namespace Debugger.AddIn.Service
{
	/// <summary>
	/// The values shown at earlier stops, so that one which differs can be marked, as Visual Studio does. Reading a value several times
	/// at one stop, in several windows, gives the same answer each time.
	/// </summary>
	public sealed class ValueHistory
	{
		sealed class Entry
		{
			public string Value;
			public string Before;
			public int Stop;
		}

		readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();

		/// <summary>The history of the programs being debugged. On the main thread.</summary>
		public static ValueHistory Current { get; } = new ValueHistory();

		/// <summary>Notes the value at the stop numbered <paramref name="stop"/>; true when it was another one when last seen before that stop.</summary>
		public bool IsChanged(string key, string value, int stop)
		{
			if (!entries.TryGetValue(key, out var entry)) {
				entries.Add(key, new Entry { Value = value, Stop = stop });
				return false;
			}
			if (entry.Stop != stop) {
				entry.Before = entry.Value;
				entry.Stop = stop;
			}
			entry.Value = value;
			return entry.Before != null && entry.Before != value;
		}

		public void Clear() => entries.Clear();

		/// <summary>
		/// <see cref="IsChanged"/> for the variable, expression or "variable/member" <paramref name="path"/> in the method of the current
		/// frame. An object's ID is not part of its value.
		/// </summary>
		internal static bool IsChangedHere(string path, string value)
		{
			var frame = WindowsDebugger.CurrentStackFrame;
			if (frame == null || path == null || value == null)
				return false;
			return Current.IsChanged(RuntimeHelpers.GetHashCode(WindowsDebugger.CurrentSession) + "|" + frame.Name + "|" + path,
				ValueNode.WithoutObjectId(value), WindowsDebugger.Instance.CurrentStopSequence);
		}
	}
}
