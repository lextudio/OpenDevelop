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
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using Debugger.AddIn.Pads.Controls;
using Debugger.AddIn.TreeModel;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.ILSpy.Controls.TreeView;
using Debugger.AddIn;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// What the <see cref="WatchPad"/> tool window shows. There is one, created on the UI thread when it is first needed.
	/// The toolbar commands (<c>AddWatchCommand</c>, ...) receive it as their owner.
	/// </summary>
	sealed class WatchPadViewModel
	{
		readonly Grid panel;
		readonly ToolBar toolBar;
		readonly SharpTreeView tree;
		readonly TreeExpansion expansion = new TreeExpansion();

		public SharpTreeView Tree {
			get { return tree; }
		}

		public SharpTreeNodeCollection Items {
			get { return tree.Root.Children; }
		}

		static WatchPadViewModel instance;

		public static WatchPadViewModel Instance => instance ??= new WatchPadViewModel();

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		/// <summary>The search box over the rows.</summary>
		internal VariableSearchBar SearchBar { get; }

		WatchPadViewModel()
		{
			var res = new CommonResources();
			res.InitializeComponent();

			panel = new Grid();

			toolBar = ToolBarService.CreateToolBar(panel, this, global::Debugger.AddIn.DebuggerExtension.WatchToolBar.AddInTreePath);
			panel.Children.Add(toolBar);

			tree = new SharpTreeView();
			tree.Root = new WatchRootNode();
			tree.ShowRoot = false;
			tree.View = (GridView)res["variableGridView"];
			tree.SetValue(GridViewColumnAutoSize.AutoWidthProperty, "50%;25%;25%");
			tree.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs e) {
				if (this.tree.SelectedItem == null) {
					AddWatch(focus: true);
				}
			};
			var searched = VariableSearchBar.Wrap(tree, out var searchBar);
			SearchBar = searchBar;
			panel.Children.Add(searched);

			panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

			Grid.SetRow(searched, 1);
			Control = panel;

			WindowsDebugger.RefreshingPads += RefreshPad;
			// Raised from any thread (session start and stop); the tree is a WPF collection.
			ExternalDebugSessions.Changed += () => SD.MainThread.InvokeAsyncAndForget(RefreshPad);
			RefreshPad();
		}

		public void AddWatch(string expression = null, bool focus = false)
		{
			var node = MakeNode(expression);
			this.Items.Add(node);

			if (focus) {
				var view = tree.View as SharpGridView;
				_ = tree.Dispatcher.BeginInvoke(
					DispatcherPriority.Input, (System.Action)delegate {
						var container = tree.ItemContainerGenerator.ContainerFromItem(node) as SharpTreeViewItem;
						if (container == null) return;
						var textBox = container.NodeView.FindAncestor<StackPanel>().FindName("name") as AutoCompleteTextBox;
						if (textBox == null) return;
						textBox.FocusEditor();
					});
			}
		}

		/// <summary>The watched expressions as "od.debug.pad-snapshot" reports them.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			while (Items.OfType<SharpTreeNodeAdapter>().FirstOrDefault(n => !n.Evaluated.IsCompleted) is { } waiting)
				await waiting.Evaluated.ConfigureAwait(true);
			return Items.OfType<SharpTreeNodeAdapter>()
				.Select(n => (object)new { n.Node.Name, n.Node.Value, n.Node.Type }).ToArray();
		}

		SharpTreeNodeAdapter MakeNode(string name, TreeNode previous = null)
		{
			AddInLog.Log.Info("Evaluating watch: " + name);
			var node = new ValueNode(null, name, name);
			if (previous != null)
				node.ShowMeanwhile(previous);
			node.CanDelete = true;
			node.CanSetName = true;
			node.PropertyChanged += (s, e) => {
				if (e.PropertyName == "Name") {
					node.Refresh();
					WindowsDebugger.RefreshPads();
				}
			};
			return node.ToSharpTreeNode();
		}

		void RefreshPad()
		{
			var session = WindowsDebugger.CurrentSession;
			bool browserPaused = ExternalDebugSessions.BrowserFocused && ExternalDebugSessions.Current is IExternalDebugSession { IsPaused: true };
			if ((session != null && session.IsPaused) || browserPaused) {
				var watched = this.Items.OfType<SharpTreeNodeAdapter>()
					.Select(n => n.Node)
					.ToList();
				expansion.Keep(this.Items);
				this.Items.Clear();
				foreach (var node in watched) {
					this.Items.Add(MakeNode(node.Name, node));
				}
				_ = PadRefresh.LogFailureAsync(expansion.RestoreAsync(this.Items), "Watch");
			}
		}
	}
}
