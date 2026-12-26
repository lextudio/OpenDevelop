#nullable enable
using System.ComponentModel.Design;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>The operation of the designer host (<c>design/apply-layout</c>) for each command of the Format menu.</summary>
	static class LayoutOperations
	{
		static readonly (CommandID Command, string Operation)[] all = {
			(StandardCommands.AlignToGrid, "align-to-grid"),
			(StandardCommands.SizeToGrid, "size-to-grid"),
			(StandardCommands.AlignLeft, "align-left"),
			(StandardCommands.AlignRight, "align-right"),
			(StandardCommands.AlignTop, "align-top"),
			(StandardCommands.AlignBottom, "align-bottom"),
			// The commands are named after the line that the controls are put on: a horizontal line ("Middles") sets Top.
			(StandardCommands.AlignHorizontalCenters, "align-vertical-centers"),
			(StandardCommands.AlignVerticalCenters, "align-horizontal-centers"),
			(StandardCommands.SizeToControl, "same-size"),
			(StandardCommands.SizeToControlWidth, "same-width"),
			(StandardCommands.SizeToControlHeight, "same-height"),
			(StandardCommands.CenterHorizontally, "center-horizontal"),
			(StandardCommands.CenterVertically, "center-vertical"),
			(StandardCommands.HorizSpaceMakeEqual, "horizontal-space-equal"),
			(StandardCommands.HorizSpaceIncrease, "horizontal-space-increase"),
			(StandardCommands.HorizSpaceDecrease, "horizontal-space-decrease"),
			(StandardCommands.HorizSpaceConcatenate, "horizontal-space-concatenate"),
			(StandardCommands.VertSpaceMakeEqual, "vertical-space-equal"),
			(StandardCommands.VertSpaceIncrease, "vertical-space-increase"),
			(StandardCommands.VertSpaceDecrease, "vertical-space-decrease"),
			(StandardCommands.VertSpaceConcatenate, "vertical-space-concatenate")
		};

		/// <summary>Null for a command that is none of the layout.</summary>
		public static string? Of(CommandID command)
		{
			foreach (var entry in all)
				if (entry.Command.Equals(command)) return entry.Operation;
			return null;
		}
	}
}
