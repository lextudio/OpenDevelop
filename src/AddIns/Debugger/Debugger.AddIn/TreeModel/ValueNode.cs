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

using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

using Debugger.AddIn.Service;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Services;

namespace Debugger.AddIn.TreeModel
{
	/// <summary>
	/// Tree node which represents a DAP variable (local/parameter/field/watch expression).
	/// Unlike the old ICorDebug-backed version, there is no live reflection over a client-side
	/// type system: values, types and the "has children" flag all come pre-formatted from the
	/// adapter (SharpDbg), and children are lazily fetched on demand via the DAP "variables"
	/// request using <c>variablesReference</c>. A local, a parameter and the members and elements of an expanded value can be given a
	/// new value with the DAP "setVariable" request when the adapter supports it; <c>this</c> and watch expressions themselves cannot
	/// (a watch would need "setExpression").
	/// DebuggerDisplayAttribute formatting, custom IEnumerable/IList flattening and hex/decimal integer display options are the
	/// adapter's: it decides how a value prints.
	/// </summary>
	public class ValueNode : TreeNode
	{
		int variablesReference;
		string evaluateExpression;
		/// <summary>The scope or expanded value this variable was read from, for "setVariable"; 0 for anything that cannot be set.</summary>
		readonly int containerReference;
		readonly string variableName;
		/// <summary>What <see cref="ValueHistory"/> knows the value by; null when it is not followed.</summary>
		readonly string path;

		/// <summary>The last value change sent to the debuggee, for tests to wait on; null before any.</summary>
		public System.Threading.Tasks.Task<bool> LastCommit { get; private set; }

		public string FullText {
			get { return this.Value; }
		}

		public string ErrorMessage { get; private set; }

		/// <summary>The adapter answered that the expression could not be evaluated; <see cref="Value"/> holds its message.</summary>
		public bool EvaluationFailed { get; private set; }

		/// <summary>Wraps an already-fetched variable that cannot be given a new value.</summary>
		public ValueNode(IImage image, DapVariableInfo variable)
			: this(image, variable, 0)
		{
		}

		/// <summary>
		/// Wraps a variable read from the scope or the expanded value <paramref name="containerReference"/>, so that its value can be
		/// edited when the adapter supports "setVariable". <paramref name="path"/>: the names on the way to it, to tell a changed value.
		/// </summary>
		public ValueNode(IImage image, DapVariableInfo variable, int containerReference, string path = null)
			: base(image, variable.Name, variable.Value ?? string.Empty, variable.Type ?? string.Empty, null)
		{
			this.path = path;
			this.containerReference = containerReference;
			this.variableName = variable.Name;
			this.CanSetValue = containerReference > 0 && IsAssignableName(variable.Name)
				&& WindowsDebugger.CurrentSession?.Capabilities?.SupportsSetVariable == true;
			this.variablesReference = variable.VariablesReference;
			this.evaluateExpression = !string.IsNullOrEmpty(variable.EvaluateName) ? variable.EvaluateName : variable.Name;
			UpdateContextMenu();
			if (variablesReference > 0) {
				this.GetChildren = LoadChildren;
			}
			UpdateVisualizerCommands();
			this.HasChanged = ValueHistory.IsChangedHere(path, this.Value);
		}

		/// <summary>Evaluates an arbitrary expression against the current stack frame (Watch, tooltips).</summary>
		public ValueNode(IImage image, string name, string expression)
			: base(image, name, string.Empty, string.Empty, null)
		{
			this.evaluateExpression = expression;
			this.path = expression;
			Refresh();
		}

		public void Refresh()
		{
			if (string.IsNullOrWhiteSpace(evaluateExpression)) {
				this.Value = string.Empty;
				this.Type = string.Empty;
				this.GetChildren = null;
				this.HasChanged = false;
				return;
			}

			try {
				if (ExternalDebugSessions.BrowserFocused && ExternalDebugSessions.Current is IExternalDebugSession { IsPaused: true } external
					&& external is IExternalDebugInspection inspection) {
					// A paused browser session: evaluate on the selected browser frame (off the UI thread, so the wait cannot deadlock).
					var frame = ExternalDebugSessions.SelectedFrameId ?? inspection.GetStackFrames().FirstOrDefault()?.Id;
					var pauseVersion = inspection.PauseVersion;
					var browserValue = frame == null ? null : System.Threading.Tasks.Task.Run(() => inspection.EvaluateAsync(frame, evaluateExpression, default)).GetAwaiter().GetResult();
					// Resumed or replaced while evaluating: the value belongs to a pause that is gone, so show none.
					bool stale = !ReferenceEquals(ExternalDebugSessions.Current, external) || !external.IsPaused || inspection.PauseVersion != pauseVersion;
					this.Value = stale ? string.Empty : browserValue?.Value ?? string.Empty;
					this.Type = stale ? string.Empty : browserValue?.Type ?? string.Empty;
					this.variablesReference = 0;
					this.GetChildren = null;
					this.ErrorMessage = null;
					this.EvaluationFailed = false;
					this.ContextMenuAddInTreeEntry = DebuggerExtension.ValueNodeMenu.AddInTreePath;
					// Visualizers read the managed adapter's variables; a browser value has none, and a node refreshed across pauses must not keep old ones.
					this.VisualizerCommands = new List<IVisualizerCommand>();
					this.HasChanged = false;
					return;
				}
				var result = WindowsDebugger.EvaluateAsync(evaluateExpression, "watch").GetAwaiter().GetResult();
				this.Value = result.Value ?? string.Empty;
				this.Type = result.Type ?? string.Empty;
				this.variablesReference = result.VariablesReference;
				this.GetChildren = variablesReference > 0 ? (System.Func<IEnumerable<TreeNode>>)LoadChildren : null;
				this.ErrorMessage = null;
				this.EvaluationFailed = result.Failed;
				// The name of a watch can be edited, and its expression with it.
				this.HasChanged = !result.Failed && ValueHistory.IsChangedHere(evaluateExpression, this.Value);
				UpdateContextMenu();
				UpdateVisualizerCommands();
			} catch (System.Exception ex) {
				this.ErrorMessage = ex.Message;
				this.EvaluationFailed = false;
				this.HasChanged = false;
				this.Value = ex.Message;
				this.Type = string.Empty;
				this.GetChildren = null;
				this.ContextMenuAddInTreeEntry = DebuggerExtension.ErrorNodeMenu.AddInTreePath;
			}
		}

		/// <summary>
		/// Whether the name is one a value can be assigned to: an identifier or an array index. Groups such as "Raw View" and "Static members"
		/// are listed between the members but hold no value of their own.
		/// </summary>
		internal static bool IsAssignableName(string name)
		{
			return name is not (null or "this" or "Me") && AssignableName.IsMatch(name);
		}

		static readonly Regex AssignableName = new Regex(@"^(?:[\p{L}\p{Nl}_][\p{L}\p{Nl}\p{Nd}\p{Mn}\p{Mc}\p{Pc}]*|\[\d+(?:, ?\d+)*\])$", RegexOptions.CultureInvariant);

		IEnumerable<TreeNode> LoadChildren()
		{
			int container = variablesReference;
			return GetChildVariables().Select(v => (TreeNode)new ValueNode(SD.ResourceService.GetImage("Icons.16x16.Field"), v, container, path == null ? null : path + "/" + v.Name));
		}

		/// <summary>Sends a value typed into the value cell to the debuggee and shows what the variable then holds.</summary>
		protected override void CommitValue(string newValue)
		{
			if (!CanSetValue) {
				return;
			}
			var session = WindowsDebugger.CurrentSession;
			string oldValue = this.Value;
			// Shown at once; replaced by the adapter's text of the value, or put back when the debuggee refuses it.
			this.Value = newValue;
			LastCommit = CommitAsync(session, newValue, oldValue);
		}

		async System.Threading.Tasks.Task<bool> CommitAsync(DapSession session, string newValue, string oldValue)
		{
			try {
				if (session == null || !session.IsPaused) {
					throw new GetValueException("Process is not paused");
				}
				var result = await session.SetVariableAsync(containerReference, variableName, newValue).ConfigureAwait(true);
				this.Value = result.Value ?? newValue;
				if (!string.IsNullOrEmpty(result.Type)) {
					this.Type = result.Type;
				}
				this.variablesReference = result.VariablesReference;
				this.GetChildren = variablesReference > 0 ? (System.Func<IEnumerable<TreeNode>>)LoadChildren : null;
				UpdateContextMenu();
				UpdateVisualizerCommands();
				// Other windows may show the same value, or an expression that reads it.
				WindowsDebugger.RefreshPads();
				return true;
			} catch (System.Exception ex) {
				this.Value = oldValue;
				SD.MessageService.ShowWarning(ex.Message);
				return false;
			}
		}

		/// <summary>An object is offered a name, or to give up the one it has, which the adapter puts after its value.</summary>
		void UpdateContextMenu()
		{
			// A group such as "Raw View" has members but no type.
			bool isObject = variablesReference > 0 && !string.IsNullOrEmpty(this.Type) && WindowsDebugger.CurrentSession?.SupportsObjectIds == true;
			var menu = !isObject ? DebuggerExtension.ValueNodeMenu : HasObjectId(this.Value) ? DebuggerExtension.NamedObjectNodeMenu : DebuggerExtension.ObjectNodeMenu;
			this.ContextMenuAddInTreeEntry = menu.AddInTreePath;
		}

		internal static bool HasObjectId(string value) => value != null && ObjectIdSuffix.IsMatch(value);

		internal static string WithoutObjectId(string value) => ObjectIdSuffix.Replace(value, string.Empty);

		static readonly Regex ObjectIdSuffix = new Regex(@" \{\$\d+\}$", RegexOptions.CultureInvariant);

		/// <summary>Make Object ID and Delete Object ID.</summary>
		internal async System.Threading.Tasks.Task SetObjectIdAsync(bool create)
		{
			var session = WindowsDebugger.CurrentSession;
			if (session is not { IsPaused: true } || variablesReference == 0) {
				return;
			}
			try {
				await session.SetObjectIdAsync(variablesReference, create).ConfigureAwait(true);
			} catch (System.Exception ex) {
				// A value of a value type has members as an object does, but no identity.
				SD.MessageService.ShowWarning(ex.Message);
				return;
			}
			WindowsDebugger.RefreshPads();
		}

		IEnumerable<DapVariableInfo> GetChildVariables()
		{
			var session = WindowsDebugger.CurrentSession;
			if (session == null || variablesReference == 0) {
				return Enumerable.Empty<DapVariableInfo>();
			}
			return session.GetVariablesAsync(variablesReference).GetAwaiter().GetResult();
		}

		void UpdateVisualizerCommands()
		{
			bool hasChildren = variablesReference > 0;
			this.VisualizerCommands = Debugger.AddIn.Visualizers.VisualizerDescriptors.GetAllDescriptors()
				.Where(d => d.IsVisualizerAvailable(this.Type, this.Value, hasChildren))
				.Select(d => d.CreateVisualizerCommand(this.Name, this.Type, this.Value, GetChildVariables))
				.ToList();
		}

		/// <summary>
		/// The root of any node evaluation is a valid, paused stack frame.
		/// </summary>
		static void CheckCanEvaluate()
		{
			if (WindowsDebugger.CurrentSession == null)
				throw new GetValueException("Debugger is not running");
			if (!WindowsDebugger.CurrentSession.IsPaused)
				throw new GetValueException("Process is not paused");
			if (WindowsDebugger.CurrentStackFrame == null)
				throw new GetValueException("No stack frame selected");
		}

		/// <summary>The adapter's "Program.Add returned" in the user's language.</summary>
		static string ReturnValueName(string name)
		{
			const string suffix = " returned";
			return name.EndsWith(suffix, System.StringComparison.Ordinal)
				? StringParser.Format("${res:MainWindow.Windows.Debug.LocalVariables.Returned}", name.Substring(0, name.Length - suffix.Length)) : name;
		}

		public static IEnumerable<TreeNode> GetLocalVariables()
		{
			CheckCanEvaluate();

			var session = WindowsDebugger.CurrentSession;
			var frame = WindowsDebugger.CurrentStackFrame;
			var scopes = session.GetScopesAsync(frame.Id).GetAwaiter().GetResult();
			// What the last step's calls returned comes first, as in Visual Studio.
			foreach (var scope in scopes.OrderByDescending(s => s.IsReturnValue)) {
				if (scope.Expensive) {
					// e.g. "Globals" in some adapters - skip by default, matching the old
					// "external methods" style behavior of hiding rarely-useful noise.
					continue;
				}
				var variables = session.GetVariablesAsync(scope.VariablesReference).GetAwaiter().GetResult();
				foreach (var variable in variables) {
					if (scope.IsReturnValue) {
						variable.Name = ReturnValueName(variable.Name);
						yield return new ValueNode(SD.ResourceService.GetImage("Icons.16x16.Method"), variable);
						continue;
					}
					yield return new ValueNode(SD.ResourceService.GetImage("Icons.16x16.Local"), variable, scope.VariablesReference, variable.Name);
				}
			}
		}
	}
}
