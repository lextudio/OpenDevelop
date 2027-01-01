// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Debugger.AddIn.Pads.Controls;
using Debugger.AddIn.TreeModel;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.ILSpy.Controls.TreeView;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// Debug &gt; QuickWatch: one expression, evaluated in the current stack frame and shown as an expandable value, without
	/// adding it to the Watch window. It stays open while stepping and evaluates the expression again at each stop.
	/// </summary>
	sealed class QuickWatchWindow : Window
	{
		readonly TextBox expression;
		readonly SharpTreeView tree;

		/// <summary>The open QuickWatch window, or null.</summary>
		public static QuickWatchWindow Current { get; private set; }

		/// <summary>Shows the window for the expression (the one already open, if any), evaluated at once.</summary>
		public static QuickWatchWindow Open(string text)
		{
			if (Current == null) {
				var window = Current = new QuickWatchWindow();
				var mainWindow = SD.Workbench?.MainWindow;
				window.Owner = DialogOwner.ActiveOr(mainWindow);
				if (window.Owner is { } owner && owner != mainWindow) {
					// A floating window closes its windows with it, also when its document is docked again.
					owner.Closing += (_, _) => {
						if (Current == window && mainWindow is { IsLoaded: true })
							window.Owner = mainWindow;
					};
				}
				window.Show();
			} else {
				Current.Activate();
			}
			Current.Expression = text ?? string.Empty;
			Current.Reevaluate();
			Current.expression.Focus();
			Current.expression.SelectAll();
			return Current;
		}

		QuickWatchWindow()
		{
			Title = StringParser.Parse("${res:MainWindow.Windows.Debug.QuickWatch.Title}");
			Style = GlobalStyles.WindowStyle;
			Width = 560;
			Height = 380;
			MinWidth = 320;
			MinHeight = 200;
			WindowStartupLocation = WindowStartupLocation.CenterOwner;
			ShowInTaskbar = false;

			var res = new CommonResources();
			res.InitializeComponent();

			expression = new TextBox { Margin = new Thickness(0, 2, 6, 2), VerticalContentAlignment = VerticalAlignment.Center };
			expression.KeyDown += (_, e) => {
				if (e.Key == Key.Enter) {
					Reevaluate();
					e.Handled = true;
				}
			};
			var reevaluate = Button("${res:MainWindow.Windows.Debug.QuickWatch.Reevaluate}", Reevaluate);
			reevaluate.IsDefault = true;
			var addWatch = Button("${res:MainWindow.Windows.Debug.Watch.AddWatch}", AddWatch);
			var close = Button("${res:Global.Close}", Close);
			close.IsCancel = true;

			var top = new DockPanel { Margin = new Thickness(6) };
			var label = new TextBlock { Text = StringParser.Parse("${res:MainWindow.Windows.Debug.QuickWatch.Expression}"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
			DockPanel.SetDock(label, Dock.Left);
			DockPanel.SetDock(reevaluate, Dock.Right);
			top.Children.Add(label);
			top.Children.Add(reevaluate);
			top.Children.Add(expression);

			tree = new SharpTreeView {
				Root = new WatchRootNode(),
				ShowRoot = false,
				View = (GridView)res["variableGridView"],
				Margin = new Thickness(6, 0, 6, 0),
			};
			tree.SetValue(GridViewColumnAutoSize.AutoWidthProperty, "50%;25%;25%");

			var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(6) };
			buttons.Children.Add(addWatch);
			buttons.Children.Add(close);

			var layout = new DockPanel();
			DockPanel.SetDock(top, Dock.Top);
			DockPanel.SetDock(buttons, Dock.Bottom);
			layout.Children.Add(top);
			layout.Children.Add(buttons);
			layout.Children.Add(tree);
			Content = layout;

			WindowsDebugger.RefreshingPads += Reevaluate;
			Closed += delegate {
				WindowsDebugger.RefreshingPads -= Reevaluate;
				if (Current == this)
					Current = null;
			};
		}

		static Button Button(string text, System.Action click)
		{
			var button = new Button { Content = StringParser.Parse(text), Style = GlobalStyles.ButtonStyle, Margin = new Thickness(6, 0, 0, 0), MinWidth = 80 };
			button.Click += (_, _) => click();
			return button;
		}

		public string Expression {
			get => expression.Text;
			set => expression.Text = value;
		}

		/// <summary>The value shown: the evaluated expression's node, or null before anything was evaluated.</summary>
		public TreeNode Value => tree.Root.Children.OfType<SharpTreeNodeAdapter>().FirstOrDefault()?.Node;

		/// <summary>Evaluates the expression again in the current stack frame.</summary>
		public void Reevaluate()
		{
			tree.Root.Children.Clear();
			string text = Expression.Trim();
			if (text.Length == 0)
				return;
			tree.Root.Children.Add(new ValueNode(null, text, text).ToSharpTreeNode());
		}

		/// <summary>Adds the expression to the Watch window, as VS's Add Watch button does.</summary>
		public void AddWatch()
		{
			string text = Expression.Trim();
			if (text.Length > 0)
				WatchPadViewModel.Instance.AddWatch(text);
		}
	}
}
