using System;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.ContainerManager
{
	/// <summary>Tools &gt; Container Manager: shows the Containers pad.</summary>
	public sealed class ShowContainerPadCommand : AbstractMenuCommand
	{
		public override void Run() => SD.Workbench.GetPad(typeof(ContainerPad))?.BringPadToFront();
	}

	/// <summary>Forces ContainerManager.dll to load at startup so DevFlow can discover od.containers.* actions.</summary>
	public sealed class RegisterDevFlowActionsCommand : DevFlowActionRegistrationCommand
	{
	}

	/// <summary>Base of the pad's toolbar commands: runs one <see cref="PadAction"/> and enables itself with the selection.</summary>
	public abstract class ContainerPadCommand : AbstractMenuCommand
	{
		protected abstract PadAction Action { get; }
		// Owner is only assigned inside Execute, but enablement is asked before that, so use the live pad.
		ContainerPad? Pad => Owner as ContainerPad ?? ContainerPad.Current;
		public override bool IsEnabled => Pad?.CanExecute(Action) ?? false;
		public override void Run() => Pad?.Execute(Action);
	}

	public sealed class RefreshContainersCommand : ContainerPadCommand { protected override PadAction Action => PadAction.Refresh; }
	public sealed class NewContainerCommand : ContainerPadCommand { protected override PadAction Action => PadAction.NewContainer; }
	public sealed class StartContainerCommand : ContainerPadCommand { protected override PadAction Action => PadAction.Start; }
	public sealed class StopContainerCommand : ContainerPadCommand { protected override PadAction Action => PadAction.Stop; }
	public sealed class DeleteContainerCommand : ContainerPadCommand { protected override PadAction Action => PadAction.Delete; }
	public sealed class ContainerShellCommand : ContainerPadCommand { protected override PadAction Action => PadAction.Shell; }
	public sealed class ContainerLogsCommand : ContainerPadCommand { protected override PadAction Action => PadAction.Logs; }
	public sealed class InspectContainerCommand : ContainerPadCommand { protected override PadAction Action => PadAction.Inspect; }
	public sealed class PullImageCommand : ContainerPadCommand { protected override PadAction Action => PadAction.PullImage; }
	public sealed class BuildImageCommand : ContainerPadCommand { protected override PadAction Action => PadAction.BuildImage; }
	public sealed class DeleteImageCommand : ContainerPadCommand { protected override PadAction Action => PadAction.DeleteImage; }
	public sealed class ToggleDetailsCommand : ContainerPadCommand { protected override PadAction Action => PadAction.ToggleDetails; }
	public sealed class StopServiceCommand : ContainerPadCommand { protected override PadAction Action => PadAction.StopService; }

	/// <summary>Opens shells and log followers in the integrated Terminal, or reports that it is missing.</summary>
	public static class ContainerTerminal
	{
		public static async Task OpenAsync(TerminalCommand command, string title, string sessionKey)
		{
			var host = SD.Services.GetService(typeof(ITerminalHost)) as ITerminalHost
				?? throw new ContainerOperationException("The integrated Terminal add-in is not available.");
			await host.OpenTerminalAsync(new TerminalLaunchRequest {
				Executable = command.Executable,
				Arguments = command.Arguments,
				Title = title,
				SessionKey = sessionKey,
			});
		}
	}
}
