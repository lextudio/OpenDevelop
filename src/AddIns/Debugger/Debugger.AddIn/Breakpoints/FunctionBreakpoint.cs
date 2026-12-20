using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Media;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Project;

namespace Debugger.AddIn.Breakpoints
{
	/// <summary>
	/// A breakpoint on a method by its name (DAP "setFunctionBreakpoints"): the program stops when any method of that name, or
	/// of that qualified name, is entered, in every overload. It belongs to no file, so it is not a bookmark; the Breakpoints
	/// window lists it with the line breakpoints.
	/// </summary>
	public sealed class FunctionBreakpoint : INotifyPropertyChanged, IHaveStateEnabled
	{
		string condition;
		bool isEnabled = true;
		bool isHealthy = true;
		string message;

		public FunctionBreakpoint(string functionName)
		{
			FunctionName = functionName ?? throw new ArgumentNullException(nameof(functionName));
		}

		public event PropertyChangedEventHandler PropertyChanged;

		/// <summary>The method's name as typed: <c>ComputeGreeting</c>, <c>Program.Main</c> or a namespace-qualified name.</summary>
		public string FunctionName { get; }

		public bool IsEnabled {
			get => isEnabled;
			set {
				if (isEnabled == value) return;
				isEnabled = value;
				Changed(nameof(IsEnabled), nameof(ImageSource));
				FunctionBreakpoints.OnChanged();
			}
		}

		/// <summary>An expression that must be true for the program to stop.</summary>
		public string Condition {
			get => condition;
			set {
				value = string.IsNullOrWhiteSpace(value) ? null : value;
				if (condition == value) return;
				condition = value;
				Changed(nameof(Condition), nameof(ImageSource));
				FunctionBreakpoints.OnChanged();
			}
		}

		/// <summary>False when the debugger found no method of the name: <see cref="StatementText"/> then says why.</summary>
		public bool IsHealthy {
			get => isHealthy;
			internal set {
				if (isHealthy == value) return;
				isHealthy = value;
				Changed(nameof(IsHealthy), nameof(ImageSource));
			}
		}

		/// <summary>What the Breakpoints window shows in its location column.</summary>
		public string LocationText => FunctionName + "()";

		/// <summary>The debugger's message about the breakpoint, shown beside the location: why it is not bound.</summary>
		public string StatementText {
			get => message;
			internal set {
				if (message == value) return;
				message = value;
				Changed(nameof(StatementText));
			}
		}

		public ImageSource ImageSource {
			get {
				bool hasCondition = !string.IsNullOrEmpty(Condition);
				string name = !IsEnabled ? "Bookmarks.DisabledBreakpoint"
					: IsHealthy ? (hasCondition ? "Bookmarks.BreakpointConditional" : "Bookmarks.Breakpoint")
					: (hasCondition ? "Bookmarks.UnhealthyBreakpointConditional" : "Bookmarks.UnhealthyBreakpoint");
				return SD.ResourceService.GetImage(name)?.ImageSource;
			}
		}

		void Changed(params string[] names)
		{
			foreach (string name in names)
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
		}
	}

	/// <summary>
	/// The function breakpoints of the open solution, kept in its preferences (like the line breakpoints, they stay with the
	/// solution on this machine). UI thread only.
	/// </summary>
	public static class FunctionBreakpoints
	{
		const string PreferencesKey = "Debugger.FunctionBreakpoints";
		static bool loading;
		static bool subscribed;

		public static ObservableCollection<FunctionBreakpoint> All { get; } = new ObservableCollection<FunctionBreakpoint>();

		/// <summary>Raised after a function breakpoint was added, removed, enabled, disabled or given another condition.</summary>
		public static event EventHandler Changed;

		/// <summary>Reads the solution's function breakpoints, and follows the opening and closing of solutions from now on.</summary>
		public static void EnsureLoaded()
		{
			if (subscribed) return;
			subscribed = true;
			SD.ProjectService.SolutionOpened += (_, e) => Load(e.Solution);
			SD.ProjectService.SolutionClosed += (_, _) => Load(null);
			Load(SD.ProjectService.CurrentSolution);
		}

		public static FunctionBreakpoint Add(string functionName, string condition = null)
		{
			EnsureLoaded();
			functionName = functionName?.Trim();
			if (string.IsNullOrEmpty(functionName))
				throw new ArgumentException("A function breakpoint needs a method name.", nameof(functionName));
			var existing = All.FirstOrDefault(b => b.FunctionName == functionName);
			if (existing != null) {
				existing.IsEnabled = true;
				return existing;
			}
			loading = true;
			var breakpoint = new FunctionBreakpoint(functionName) { Condition = condition };
			loading = false;
			All.Add(breakpoint);
			OnChanged();
			return breakpoint;
		}

		public static void Remove(FunctionBreakpoint breakpoint)
		{
			if (All.Remove(breakpoint))
				OnChanged();
		}

		public static void RemoveAll()
		{
			if (All.Count == 0) return;
			All.Clear();
			OnChanged();
		}

		public static void SetEnabled(bool enabled)
		{
			loading = true;
			try {
				foreach (var breakpoint in All)
					breakpoint.IsEnabled = enabled;
			} finally {
				loading = false;
			}
			OnChanged();
		}

		internal static void OnChanged()
		{
			if (loading) return;
			Save();
			Changed?.Invoke(null, EventArgs.Empty);
		}

		static void Load(ISolution solution)
		{
			loading = true;
			try {
				All.Clear();
				if (solution == null) return;
				foreach (string entry in solution.Preferences.GetList<string>(PreferencesKey)) {
					// "enabled|condition|name", the condition escaped (it can hold a '|'); a method name cannot.
					string[] parts = entry.Split('|', 3);
					if (parts.Length != 3 || string.IsNullOrEmpty(parts[2])) continue;
					All.Add(new FunctionBreakpoint(parts[2]) {
						IsEnabled = parts[0] != "0",
						Condition = Uri.UnescapeDataString(parts[1]),
					});
				}
			} finally {
				loading = false;
			}
			Changed?.Invoke(null, EventArgs.Empty);
		}

		static void Save()
		{
			var solution = SD.ProjectService.CurrentSolution;
			if (solution == null) return;
			solution.Preferences.SetList(PreferencesKey, All.Select(b => (b.IsEnabled ? "1" : "0") + "|" + Uri.EscapeDataString(b.Condition ?? string.Empty) + "|" + b.FunctionName).ToList());
		}
	}
}
