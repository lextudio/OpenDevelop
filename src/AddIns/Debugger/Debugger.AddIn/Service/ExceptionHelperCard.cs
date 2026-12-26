// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using ICSharpCode.Core.Presentation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Services;

namespace Debugger.AddIn.Service
{
	/// <summary>
	/// The card shown at the line where the program stopped on an exception, as Visual Studio's exception helper: the type, the
	/// message, the stack trace on demand, Copy Details, and for a handled exception whether that type stops the program again.
	/// The program stays stopped; Continue or Stop goes on as usual, and the card closes when the program runs on.
	/// </summary>
	static class ExceptionHelperCard
	{
		/// <summary>The open card, or null.</summary>
		internal static Popup Current { get; private set; }

		/// <summary>Whether the card has its window, not only that it was asked to open.</summary>
		internal static bool IsShown => Current is { IsOpen: true, Child: { } child } && PresentationSource.FromVisual(child) != null;

		/// <summary>The exception the open card shows.</summary>
		internal static DapExceptionInfo Exception { get; private set; }

		/// <summary>"Break on handled ...", or null when the exception is unhandled.</summary>
		internal static CheckBox BreakOnHandled { get; private set; }

		/// <summary>The stack trace, shown by "Show Exception Details".</summary>
		internal static FrameworkElement DetailsView { get; private set; }

		public static void Show(DapExceptionInfo exception, int line, int column)
		{
			SD.MainThread.VerifyAccess();
			Close();
			Exception = exception;
			string type = TypeName(exception);

			var panel = new StackPanel { Margin = new Thickness(10, 8, 10, 10), MaxWidth = 520 };
			var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
			var close = new Button { Content = "✕", Padding = new Thickness(6, 0, 6, 0), ToolTip = StringParser.Parse("${res:Global.Close}") };
			close.Click += (_, _) => Close();
			DockPanel.SetDock(close, Dock.Right);
			header.Children.Add(close);
			header.Children.Add(new TextBlock {
				Text = StringParser.Parse(exception.IsUnhandled ? "${res:MainWindow.Windows.Debug.ExceptionForm.Title.Unhandled}" : "${res:MainWindow.Windows.Debug.ExceptionForm.Title.Handled}"),
				FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
			});
			panel.Children.Add(header);
			panel.Children.Add(new TextBlock { Text = type.Length > 0 ? type : "Exception", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
			string message = exception.Message ?? exception.Description;
			if (!string.IsNullOrEmpty(message))
				panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
			foreach (string inner in exception.InnerExceptions ?? Array.Empty<string>()) {
				panel.Children.Add(new TextBlock {
					Text = StringParser.Parse("${res:MainWindow.Windows.Debug.ExceptionForm.InnerException}") + " " + inner,
					TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
				});
			}

			var details = new TextBox {
				Text = exception.StackTrace ?? string.Empty, IsReadOnly = true, TextWrapping = TextWrapping.NoWrap,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				MaxHeight = 220, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed,
				FontFamily = new System.Windows.Media.FontFamily("Menlo, Consolas, monospace"),
			};
			DetailsView = details;

			var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
			if (!string.IsNullOrEmpty(exception.StackTrace)) {
				var toggle = Link("${res:MainWindow.Windows.Debug.ExceptionForm.ShowExceptionDetails}");
				toggle.Click += (_, _) => {
					bool show = details.Visibility != Visibility.Visible;
					details.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
					toggle.Content = StringParser.Parse(show ? "${res:MainWindow.Windows.Debug.ExceptionForm.HideExceptionDetails}" : "${res:MainWindow.Windows.Debug.ExceptionForm.ShowExceptionDetails}");
				};
				actions.Children.Add(toggle);
			}
			var copy = Link("${res:MainWindow.Windows.Debug.ExceptionForm.CopyDetails}");
			copy.Click += (_, _) => SD.Clipboard.SetText(Details(exception));
			actions.Children.Add(copy);
			panel.Children.Add(actions);
			panel.Children.Add(details);

			BreakOnHandled = null;
			if (!exception.IsUnhandled && type.Length > 0) {
				var box = new CheckBox {
					Content = StringParser.Parse("${res:MainWindow.Windows.Debug.ExceptionForm.BreakOnHandled}", new StringTagPair("ExceptionName", type)),
					IsChecked = true, Margin = new Thickness(0, 8, 0, 0),
				};
				box.Click += (_, _) => SetBreakOnHandled(type, box.IsChecked == true);
				panel.Children.Add(box);
				BreakOnHandled = box;
			}

			var popup = new Popup {
				StaysOpen = true, AllowsTransparency = false,
				Child = new Border {
					BorderBrush = ThemeBrush.Get(SystemColors.ActiveBorderBrushKey), BorderThickness = new Thickness(1),
					Background = ThemeBrush.Get(SystemColors.WindowBrushKey), Child = panel,
				},
			};
			popup.KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
			Current = popup;
			SD.Debugger.IsProcessRunningChanged += ProcessRunningChanged;
			SD.Debugger.DebugStopped += DebugStopped;

			// The editor has just been asked to show the line: place the card under it once it is laid out.
			Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
				if (Current != popup)
					return;
				// Also for a screen position: without a target the popup belongs to the active window, and the IDE has none
				// when the program that threw is in front.
				popup.PlacementTarget = SD.Workbench?.MainWindow;
				var editor = SD.GetActiveViewContentService<ITextEditor>();
				var ui = editor?.GetService(typeof(IEditorUIService)) as IEditorUIService;
				// The file of the symbols may be gone, or shorter by now: then another one is in front, or none.
				if (ui != null && line > 0 && line <= editor.Document.LineCount) {
					Point at = ui.GetScreenPosition(line, Math.Max(1, column));
					popup.Placement = PlacementMode.AbsolutePoint;
					popup.HorizontalOffset = at.X;
					popup.VerticalOffset = at.Y + 2;
				} else {
					popup.Placement = PlacementMode.Center;
				}
				popup.IsOpen = true;
			}));
		}

		static Button Link(string text) => new Button {
			Content = StringParser.Parse(text), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(6, 1, 6, 1),
		};

		/// <summary>
		/// The exception's type: the adapter's exception id without the runtime it names (SharpDbg answers
		/// "CLR/System.InvalidOperationException"), as the exception list in Tools &gt; Options names types; empty when it has none.
		/// </summary>
		internal static string TypeName(DapExceptionInfo exception)
		{
			string id = exception.FullTypeName ?? exception.ExceptionId ?? string.Empty;
			return id.Substring(id.LastIndexOf('/') + 1).Trim();
		}

		/// <summary>What Copy Details puts on the clipboard.</summary>
		internal static string Details(DapExceptionInfo exception)
		{
			string type = TypeName(exception);
			string message = exception.Message ?? exception.Description;
			string text = (type.Length > 0 ? type : "Exception") + (string.IsNullOrEmpty(message) ? string.Empty : ": " + message);
			foreach (string inner in exception.InnerExceptions ?? Array.Empty<string>())
				text += Environment.NewLine + " ---> " + inner;
			return string.IsNullOrEmpty(exception.StackTrace) ? text : text + Environment.NewLine + exception.StackTrace;
		}

		/// <summary>Whether a handled exception of the type stops the program, kept in Tools &gt; Options &gt; Debugging's exception list.</summary>
		static void SetBreakOnHandled(string type, bool breakOnHandled)
		{
			var options = DebuggingOptions.Instance;
			options.ExceptionFilterList = WithBreakOnHandled(options.ExceptionFilterList, type, breakOnHandled);
		}

		/// <summary>
		/// The exception list with the type stopping or not, the other types as they were (see
		/// <see cref="ExceptionBreakpointFilters.Create"/>: no entry means every exception, an active entry stops, a cleared one
		/// does not, System.Exception stands for all). Cleared, the type is listed as one that does not stop; checked again, it
		/// stops, through an active entry unless the list already stops every exception.
		/// </summary>
		internal static List<ExceptionFilterEntry> WithBreakOnHandled(IEnumerable<ExceptionFilterEntry> list, string type, bool breakOnHandled)
		{
			var original = (list ?? Array.Empty<ExceptionFilterEntry>()).Where(e => !string.IsNullOrWhiteSpace(e?.Expression)).ToList();
			var entries = original.Where(e => !string.Equals(e.Expression.Trim(), type, StringComparison.Ordinal)).ToList();
			if (!breakOnHandled) {
				// The empty list stood for every exception; keep that meaning for the others once it is no longer empty.
				if (original.Count == 0)
					entries.Add(new ExceptionFilterEntry(RootException));
				entries.Add(new ExceptionFilterEntry(type) { IsActive = false });
				return entries;
			}
			bool alreadyStops = original.Count == 0
				|| entries.Any(e => e.IsActive && e.Expression.Split(separators, StringSplitOptions.RemoveEmptyEntries).Any(n => n == RootException || n == type));
			if (!alreadyStops)
				entries.Add(new ExceptionFilterEntry(type));
			return entries;
		}

		const string RootException = "System.Exception";
		static readonly char[] separators = { ',', ' ', '\t', '\r', '\n' };

		static void ProcessRunningChanged(object sender, EventArgs e)
		{
			if (SD.Debugger.IsProcessRunning)
				Close();
		}

		static void DebugStopped(object sender, EventArgs e) => Close();

		public static void Close()
		{
			if (Current == null)
				return;
			SD.Debugger.IsProcessRunningChanged -= ProcessRunningChanged;
			SD.Debugger.DebugStopped -= DebugStopped;
			Current.IsOpen = false;
			Current = null;
			Exception = null;
			BreakOnHandled = null;
			DetailsView = null;
		}
	}
}
