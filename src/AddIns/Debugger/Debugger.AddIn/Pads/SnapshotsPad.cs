// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using Debugger.AddIn.Pads.Controls;
using Debugger.AddIn.Service;
using Debugger.AddIn.Service.Dap;
using Debugger.AddIn.TreeModel;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.ILSpy.Controls.TreeView;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The snapshots breakpoints have taken instead of stopping, with the variables and the call stack of the selected one.</summary>
	[Contribution]
	public sealed class SnapshotsPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.Snapshots}", "PadIcons.Snapshots");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => SnapshotsPadViewModel.Instance.Control, cancellationToken);
	}

	/// <summary>What the <see cref="SnapshotsPad"/> tool window shows. There is one, created on the UI thread when it is first needed.</summary>
	sealed class SnapshotsPadViewModel
	{
		static SnapshotsPadViewModel instance;

		public static SnapshotsPadViewModel Instance => instance ??= new SnapshotsPadViewModel();

		readonly ListView list;
		readonly SharpTreeView tree;

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		SnapshotsPadViewModel()
		{
			var res = new CommonResources();
			res.InitializeComponent();

			list = new ListView { View = (GridView)res["snapshotsGridView"], ItemsSource = Snapshots.All, SelectionMode = SelectionMode.Single };
			list.SetValue(GridViewColumnAutoSize.AutoWidthProperty, "90;60%;40%;60");
			list.SelectionChanged += (_, _) => ShowSelected();
			list.MouseDoubleClick += (_, _) => {
				if (list.SelectedItem is DapSnapshot { FilePath: { } path } snapshot && File.Exists(path))
					SD.FileService.JumpToFilePosition(FileName.Create(path), snapshot.Line, 0);
			};

			tree = new SharpTreeView {
				Root = new SharpTreeNode(),
				ShowRoot = false,
				View = (GridView)res["variableGridView"],
				ItemContainerStyle = (Style)res["itemContainerStyle"],
			};
			tree.SetValue(GridViewColumnAutoSize.AutoWidthProperty, "50%;25%;25%");

			var grid = new Grid();
			grid.ColumnDefinitions.Add(new ColumnDefinition());
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			grid.ColumnDefinitions.Add(new ColumnDefinition());
			var splitter = new GridSplitter { Width = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch };
			Grid.SetColumn(splitter, 1);
			Grid.SetColumn(tree, 2);
			grid.Children.Add(list);
			grid.Children.Add(splitter);
			grid.Children.Add(tree);
			Control = grid;
		}

		void ShowSelected()
		{
			tree.Root.Children.Clear();
			if (list.SelectedItem is not DapSnapshot snapshot)
				return;
			foreach (var node in snapshot.Expressions.Concat(snapshot.Variables).Select(ToNode))
				tree.Root.Children.Add(node.ToSharpTreeNode());
			tree.Root.Children.Add(new TreeNode(StringParser.Parse("${res:MainWindow.Windows.Debug.CallStack}"),
				() => snapshot.Frames.Select(f => new TreeNode(f.Name, null) { Value = f.Path == null ? "" : Path.GetFileName(f.Path) + ":" + f.Line })).ToSharpTreeNode());
		}

		static TreeNode ToNode(DapSnapshotVariable variable)
		{
			bool hasMembers = variable.Variables is { Count: > 0 };
			return new TreeNode(variable.Name, !hasMembers ? null : () => {
				var members = variable.Variables.Select(ToNode);
				return variable.IsIncomplete ? members.Append(new TreeNode("\u2026", null)) : members;
			}) { Value = variable.Value, Type = variable.Type };
		}

		/// <summary>What "od.debug.pad-snapshot" reports: every snapshot with the first level of what selecting it shows.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			var result = new List<object>();
			foreach (var snapshot in Snapshots.All.ToList()) {
				list.SelectedItem = snapshot;
				var variables = new List<object>();
				foreach (var node in tree.Root.Children.OfType<SharpTreeNodeAdapter>().Select(n => n.Node).ToList())
					variables.Add(new { node.Name, node.Value, node.Type, Children = node.GetChildren == null ? 0 : (await node.GetChildren().ConfigureAwait(true)).Count() });
				result.Add(new {
					snapshot.Time, snapshot.Function, snapshot.Location, snapshot.HitCount,
					Variables = variables,
				});
			}
			return result;
		}
	}
}
