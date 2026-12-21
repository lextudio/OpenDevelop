// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System.Collections.ObjectModel;

using Debugger.AddIn.Service.Dap;

namespace Debugger.AddIn.Service
{
	/// <summary>What the breakpoints that take a snapshot have recorded since debugging was last started. Used on the UI thread.</summary>
	static class Snapshots
	{
		/// <summary>A breakpoint in a loop can go on for ever; the oldest make room.</summary>
		const int Limit = 1000;

		public static ObservableCollection<DapSnapshot> All { get; } = new ObservableCollection<DapSnapshot>();

		public static void Add(DapSnapshot snapshot)
		{
			while (All.Count >= Limit)
				All.RemoveAt(0);
			All.Add(snapshot);
		}
	}
}
