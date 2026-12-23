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
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using Debugger.AddIn.Pads.Controls;
using Debugger.AddIn.TreeModel;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Debugging;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.ILSpy.Controls.TreeView;
using Debugger.AddIn;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// What the <see cref="LocalVarPad"/> tool window shows. There is one, created on the UI thread when it is first needed.
	/// </summary>
	sealed class LocalVarPadViewModel
	{
		sealed class ExternalValueNode : SharpTreeNodeAdapter
		{
			readonly ExternalDebugValue value;
			readonly IExternalDebugInspection inspection;
			readonly IExternalDebugSession session;
			readonly long pauseVersion;
			public ExternalValueNode(ExternalDebugValue value, IExternalDebugInspection inspection, IExternalDebugSession session)
				: base(new ValueNode(SD.ResourceService.GetImage("Icons.16x16.Local"), new DapVariableInfo { Name = value.Name, Value = value.Value, Type = value.Type }))
			{ this.value = value; this.inspection = inspection; this.session = session; this.pauseVersion = inspection.PauseVersion; }
			public override bool ShowExpander => !string.IsNullOrEmpty(value.ObjectId);
			protected override async void LoadChildren()
			{
				try {
					var children = await inspection.GetChildrenAsync(value.ObjectId, default).ConfigureAwait(true);
					if (!ReferenceEquals(ExternalDebugSessions.Current, session) || !session.IsPaused || inspection.PauseVersion != pauseVersion) return;
					foreach (var child in children) Children.Add(new ExternalValueNode(child, inspection, session));
				} catch (Exception ex) { AddInLog.Log.Warn("Unable to expand external debug value: " + ex.Message); }
			}
		}
		readonly SharpTreeView tree;
		int refreshVersion;
		Task refresh = Task.CompletedTask;
		readonly TreeExpansion expansion = new TreeExpansion();

		SharpTreeNodeCollection Items {
			get { return tree.Root.Children; }
		}

		static LocalVarPadViewModel instance;

		public static LocalVarPadViewModel Instance => instance ??= new LocalVarPadViewModel();

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		/// <summary>The search box over the rows.</summary>
		internal VariableSearchBar SearchBar { get; }

		LocalVarPadViewModel()
		{
			var res = new CommonResources();
			res.InitializeComponent();

			tree = new SharpTreeView();
			tree.Root = new SharpTreeNode();
			tree.ShowRoot = false;
			tree.View = (GridView)res["variableGridView"];
			tree.ItemContainerStyle = (Style)res["itemContainerStyle"];
			tree.SetValue(GridViewColumnAutoSize.AutoWidthProperty, "50%;25%;25%");
			Control = VariableSearchBar.Wrap(tree, out var searchBar);
			SearchBar = searchBar;

			WindowsDebugger.RefreshingPads += RefreshPad;
			// Raised from any thread (session start and stop); the pads touch WPF collections.
			ExternalDebugSessions.Changed += () => SD.MainThread.InvokeAsyncAndForget(RefreshPad);
			RefreshPad();
		}

		void RefreshPad() => _ = PadRefresh.LogFailureAsync(refresh = RefreshPadAsync(), "Locals");

		/// <summary>Reads the variables again and waits until the window shows them.</summary>
		Task RefreshAndWaitAsync()
		{
			RefreshPad();
			return PadRefresh.LatestAsync(() => refresh);
		}

		async Task RefreshPadAsync()
		{
			var version = ++refreshVersion;
			var session = WindowsDebugger.CurrentSession;
			expansion.Keep(this.Items);
			if (ExternalDebugSessions.BrowserFocused && ExternalDebugSessions.Current is IExternalDebugSession { IsPaused: true } external && external is IExternalDebugInspection inspection) {
				this.Items.Clear();
				var frame = ExternalDebugSessions.SelectedFrameId ?? inspection.GetStackFrames().FirstOrDefault()?.Id;
				if (frame == null) return;
				var pauseVersion = inspection.PauseVersion;
				try {
					var variables = await inspection.GetLocalsAsync(frame, default).ConfigureAwait(true);
					if (version != refreshVersion || !ReferenceEquals(external, ExternalDebugSessions.Current) || !external.IsPaused || inspection.PauseVersion != pauseVersion) return;
					foreach (var variable in variables) {
						Items.Add(new ExternalValueNode(variable, inspection, external));
					}
				} catch (Exception ex) { AddInLog.Log.Warn("Unable to read external debug locals: " + ex.Message); }
				return;
			}
			if (session != null && session.IsPaused && WindowsDebugger.CurrentStackFrame != null) {
				IReadOnlyList<TreeNode> nodes = Array.Empty<TreeNode>();
				try {
					nodes = await ValueNode.GetLocalVariablesAsync().ConfigureAwait(true);
				} finally {
					// The rows of the last stop stay until the new ones are there, so that the window does not flicker.
					if (version == refreshVersion) {
						expansion.Keep(this.Items);
						this.Items.Clear();
						foreach (var node in nodes)
							this.Items.Add(node.ToSharpTreeNode());
					}
				}
				if (version == refreshVersion)
					await expansion.RestoreAsync(this.Items).ConfigureAwait(true);
				return;
			}
			this.Items.Clear();
		}

		/// <summary>The local <paramref name="name"/> of the refreshed window; "local/member" expands the local first. Null when there is none.</summary>
		internal async Task<TreeNode> FindNodeAsync(string name)
			=> (await FindAdapterAsync(name).ConfigureAwait(true))?.Node;

		async Task<SharpTreeNodeAdapter> FindAdapterAsync(string name)
		{
			await RefreshAndWaitAsync().ConfigureAwait(true);
			SharpTreeNodeAdapter found = null;
			IEnumerable<SharpTreeNode> level = this.Items;
			string[] path = name.Split('/');
			for (int i = 0; i < path.Length; i++) {
				found = level.OfType<SharpTreeNodeAdapter>().FirstOrDefault(n => n.Node.Name == path[i]);
				if (found == null)
					break;
				if (i < path.Length - 1) {
					found.IsExpanded = true;
					await found.LoadAsync().ConfigureAwait(true);
					level = found.Children;
				}
			}
			return found;
		}

		/// <summary>
		/// What "od.debug.locals-pad.children" does: expands the node at <paramref name="path"/> ("local/child/...", the names the
		/// window shows) as the user does, and lists the rows that appear under it.
		/// </summary>
		public async Task<object> GetChildrenAsync(string path)
		{
			SharpTreeNodeAdapter found = await FindAdapterAsync(path).ConfigureAwait(true);
			if (found == null)
				return new { success = false, error = "No row " + path };
			found.IsExpanded = true;
			await found.LoadAsync().ConfigureAwait(true);
			var children = found.Children.OfType<SharpTreeNodeAdapter>()
				.Select(n => new { n.Node.Name, n.Node.Value, n.Node.Type, n.Node.HasChildren }).ToArray();
			return new { success = true, count = children.Length, children };
		}

		/// <summary>
		/// What "od.debug.locals-pad.set-value" does: types <paramref name="value"/> into the value cell of the local
		/// <paramref name="name"/>, as the user does, and waits for the debuggee's answer. "local/member" expands the local first.
		/// </summary>
		public async Task<object> SetValueAsync(string name, string value)
		{
			TreeNode node = await FindNodeAsync(name).ConfigureAwait(true);
			if (node == null)
				return new { success = false, error = "No local named " + name };
			if (!node.CanSetValue)
				return new { success = false, error = name + " cannot be edited", node.Value };
			node.EditableValue = value;
			bool committed = node is ValueNode valueNode && valueNode.LastCommit != null && await valueNode.LastCommit.ConfigureAwait(true);
			await PadRefresh.LatestAsync(() => refresh).ConfigureAwait(true);
			// EditableValue is what the value cell shows.
			return new { success = committed, node.Value, node.EditableValue, node.Type, expanded = TreeExpansion.Capture(this.Items) };
		}

		/// <summary>What "od.debug.pad-snapshot" reports.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			await RefreshAndWaitAsync().ConfigureAwait(true);
			IEnumerable<object> items = this.Items
				.OfType<SharpTreeNodeAdapter>()
				.Select(n => (object)new { n.Node.Name, n.Node.Value, n.Node.Type, n.Node.HasChanged });
			return items.ToArray();
		}
	}
}
