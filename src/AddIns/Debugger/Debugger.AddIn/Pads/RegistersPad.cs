// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

using Debugger.AddIn;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The processor's registers as they are in the selected stack frame.</summary>
	[Contribution]
	public sealed class RegistersPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.Registers}", "PadIcons.Registers");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => RegistersPadViewModel.Instance.Control, cancellationToken);
	}

	/// <summary>What the <see cref="RegistersPad"/> tool window shows. There is one, created on the UI thread when it is first needed.</summary>
	sealed class RegistersPadViewModel
	{
		sealed class Register
		{
			public string Name { get; init; }
			public string Value { get; init; }
			public bool IsChanged { get; init; }
			/// <summary>A vector register's value as numbers, for the tooltip; null for another register.</summary>
			public string Numbers => VectorRegister.Describe(Value);
		}

		static RegistersPadViewModel instance;

		public static RegistersPadViewModel Instance => instance ??= new RegistersPadViewModel();

		readonly ListView list = new ListView();
		/// <summary>What the registers were before, to tell which have changed.</summary>
		Dictionary<string, string> previous = new Dictionary<string, string>();
		int refreshVersion;

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control => list;

		RegistersPadViewModel()
		{
			// In columns from top to bottom, as many as the window has room for.
			var panel = new FrameworkElementFactory(typeof(WrapPanel));
			panel.SetValue(WrapPanel.OrientationProperty, Orientation.Vertical);
			list.ItemsPanel = new ItemsPanelTemplate(panel);
			ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
			ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
			list.FontFamily = new FontFamily(FontService.RenderingFamilyName(SD.EditorControlService.GlobalOptions.FontFamily));

			var row = new FrameworkElementFactory(typeof(StackPanel));
			row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
			var name = new FrameworkElementFactory(typeof(TextBlock));
			name.SetBinding(TextBlock.TextProperty, new Binding(nameof(Register.Name)));
			name.SetValue(FrameworkElement.WidthProperty, 48.0);
			var value = new FrameworkElementFactory(typeof(TextBlock), "value");
			value.SetBinding(TextBlock.TextProperty, new Binding(nameof(Register.Value)));
			value.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 16, 0));
			row.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(Register.Numbers)));
			row.AppendChild(name);
			row.AppendChild(value);
			var template = new DataTemplate(typeof(Register)) { VisualTree = row };
			var changed = new DataTrigger { Binding = new Binding(nameof(Register.IsChanged)), Value = true };
			changed.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Bold, "value"));
			template.Triggers.Add(changed);
			list.ItemTemplate = template;

			WindowsDebugger.RefreshingPads += () => {
				if (list.IsVisible)
					_ = PadRefresh.LogFailureAsync(RefreshAsync(), "Registers");
			};
			list.IsVisibleChanged += (_, _) => {
				if (list.IsVisible)
					_ = PadRefresh.LogFailureAsync(RefreshAsync(), "Registers");
			};
		}

		async Task RefreshAsync()
		{
			int version = ++refreshVersion;
			var session = WindowsDebugger.CurrentSession;
			if (session is not { IsPaused: true, SupportsRegisters: true } || WindowsDebugger.CurrentStackFrame is not { } frame) {
				list.ItemsSource = Array.Empty<Register>();
				if (session == null)
					previous.Clear();
				return;
			}
			var read = await session.GetRegistersAsync(frame.Id).ConfigureAwait(true);
			if (version != refreshVersion || !session.IsPaused || !ReferenceEquals(session, WindowsDebugger.CurrentSession))
				return;
			list.ItemsSource = read.Select(r => new Register {
				Name = r.Name, Value = r.Value, IsChanged = previous.TryGetValue(r.Name, out string old) && old != r.Value,
			}).ToList();
			previous = read.ToDictionary(r => r.Name, r => r.Value);
		}

		/// <summary>What "od.debug.pad-snapshot" reports.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			await RefreshAsync().ConfigureAwait(true);
			return list.ItemsSource.Cast<Register>().Select(r => (object)new { r.Name, r.Value, r.IsChanged, r.Numbers }).ToArray();
		}
	}
}
