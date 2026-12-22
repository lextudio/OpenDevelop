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
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;
using ICSharpCode.SharpDevelop.Extensibility;
using System.Windows.Controls;
using ICSharpCode.SharpDevelop;

namespace Debugger.AddIn.TreeModel
{
	/// <summary>Copies a debugger value (a tooltip, Locals or Watch node) to the clipboard.</summary>
	[Contribution]
	public sealed class CopyCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.LocalVariables.CopyToClipboard}") {
			Placements = [DebuggerExtension.ErrorNodeMenu, DebuggerExtension.ValueNodeMenu, DebuggerExtension.ObjectNodeMenu, DebuggerExtension.NamedObjectNodeMenu],
			Icon = "Icons.16x16.CopyIcon",
			Order = 20,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var node = SDExtensibilityHost.CallerOf(context) as ValueNode;
			if (node == null)
				return;
			string text = null;
			await DebuggerExtension.OnMainThread(() => text = node.FullText);
			await Extensibility.Shell().SetClipboardTextAsync(text ?? string.Empty, cancellationToken);
		}
	}

	/// <summary>Names an object <c>$1</c>, <c>$2</c>...: a watch of that name shows it wherever the program stops.</summary>
	[Contribution]
	public sealed class MakeObjectIdCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.LocalVariables.MakeObjectID}") {
			Placements = [DebuggerExtension.ObjectNodeMenu],
			Order = 30,
			SeparatorBefore = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SDExtensibilityHost.CallerOf(context) is ValueNode node
				? DebuggerExtension.OnMainThread(() => node.SetObjectIdAsync(create: true).FireAndForget()) : Task.CompletedTask;
	}

	[Contribution]
	public sealed class DeleteObjectIdCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.LocalVariables.DeleteObjectID}") {
			Placements = [DebuggerExtension.NamedObjectNodeMenu],
			Order = 30,
			SeparatorBefore = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SDExtensibilityHost.CallerOf(context) is ValueNode node
				? DebuggerExtension.OnMainThread(() => node.SetObjectIdAsync(create: false).FireAndForget()) : Task.CompletedTask;
	}

	/// <summary>Shows the whole error of a value whose evaluation failed.</summary>
	[Contribution]
	public sealed class ShowFullErrorCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.LocalVariables.ShowFullError}") {
			Placements = [DebuggerExtension.ErrorNodeMenu],
			Order = 10,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var node = SDExtensibilityHost.CallerOf(context) as ValueNode;
			return node?.ErrorMessage == null ? Task.CompletedTask
				: Extensibility.Shell().ShowPromptAsync(node.ErrorMessage, PromptOptions.ErrorConfirm, cancellationToken);
		}
	}

	/// <summary>
	/// "Hexadecimal Display" in the context menu of a value in the Locals, Autos and Watch windows and the data tips, as in
	/// Visual Studio: integers are shown in hexadecimal until it is turned off. A single expression can ask for either with the
	/// ",h" and ",d" format specifiers.
	/// </summary>
	[Contribution]
	public sealed class ToggleHexadecimalDisplayCommand : ToggleCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.LocalVariables.ShowInHexadecimal}") {
			Placements = [DebuggerExtension.ValueNodeMenu, DebuggerExtension.ObjectNodeMenu, DebuggerExtension.NamedObjectNodeMenu],
			Order = 40,
			SeparatorBefore = true,
		};

		public override Task InitializeAsync(CancellationToken cancellationToken)
		{
			Service.Dap.DebuggerValueFormat.HexChanged += OnHexChanged;
			IsChecked = Service.Dap.DebuggerValueFormat.Hex;
			return Task.CompletedTask;
		}

		void OnHexChanged(object sender, EventArgs e) => IsChecked = Service.Dap.DebuggerValueFormat.Hex;

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => Service.Dap.DebuggerValueFormat.SetHex(!Service.Dap.DebuggerValueFormat.Hex));

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing)
				Service.Dap.DebuggerValueFormat.HexChanged -= OnHexChanged;
			base.Dispose(isDisposing);
		}
	}
}
