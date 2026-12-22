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

using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Gui.Pads;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace Debugger.AddIn
{
	/// <summary>Keeps the threads selected in the Threads pad suspended while the others run.</summary>
	[Contribution]
	public sealed class FreezeThreadsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Threads.Freeze}") {
			Placements = [DebuggerExtension.ThreadMenu],
			Order = 10,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SDExtensibilityHost.CallerOf(context) is ThreadsPadViewModel pad
				? DebuggerExtension.OnMainThread(() => pad.SetSelectedThreadsFrozenAsync(true).FireAndForget()) : Task.CompletedTask;
	}

	/// <summary>Flags the threads selected in the Threads pad, to find them again.</summary>
	[Contribution]
	public sealed class FlagThreadsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Threads.Flag}") {
			Placements = [DebuggerExtension.ThreadMenu, DebuggerExtension.FrozenThreadMenu, DebuggerExtension.UnfreezableThreadMenu],
			Order = 20,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SDExtensibilityHost.CallerOf(context) is ThreadsPadViewModel pad
				? DebuggerExtension.OnMainThread(() => pad.SetSelectedThreadsFlaggedAsync(true).FireAndForget()) : Task.CompletedTask;
	}

	/// <summary>Takes the flags of the threads selected in the Threads pad away.</summary>
	[Contribution]
	public sealed class UnflagThreadsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Threads.Unflag}") {
			Placements = [DebuggerExtension.ThreadMenu, DebuggerExtension.FrozenThreadMenu, DebuggerExtension.UnfreezableThreadMenu],
			Order = 30,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SDExtensibilityHost.CallerOf(context) is ThreadsPadViewModel pad
				? DebuggerExtension.OnMainThread(() => pad.SetSelectedThreadsFlaggedAsync(false).FireAndForget()) : Task.CompletedTask;
	}

	/// <summary>Lets the frozen threads selected in the Threads pad run again.</summary>
	[Contribution]
	public sealed class ThawThreadsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Threads.Thaw}") {
			Placements = [DebuggerExtension.FrozenThreadMenu],
			Order = 10,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SDExtensibilityHost.CallerOf(context) is ThreadsPadViewModel pad
				? DebuggerExtension.OnMainThread(() => pad.SetSelectedThreadsFrozenAsync(false).FireAndForget()) : Task.CompletedTask;
	}
}
