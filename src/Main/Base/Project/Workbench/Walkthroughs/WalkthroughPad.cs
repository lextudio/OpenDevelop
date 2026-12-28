#nullable enable
using System.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>The pad of the walkthroughs; see <see cref="WalkthroughView"/>.</summary>
	public sealed class WalkthroughPad : AbstractPadContent
	{
		readonly WalkthroughView view = new(WalkthroughService.Current);

		public override object Control => view;

		/// <summary>Opens the pad with the steps of a walkthrough, or with the list when there is none of this id.</summary>
		public static void Show(string? id)
		{
			PadDescriptor pad = SD.Workbench.GetPad(typeof(WalkthroughPad));
			if (pad == null)
				return;
			pad.BringPadToFront();
			if (pad.PadContent is not WalkthroughPad content)
				return;
			if (WalkthroughService.Current.Walkthroughs.FirstOrDefault(walkthrough => walkthrough.Id == id) is { } chosen)
				content.view.Show(chosen);
			else
				content.view.ShowList();
		}
	}

	/// <summary>Help &gt; Walkthroughs.</summary>
	[Contribution]
	public sealed class ShowWalkthroughsCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Walkthrough.Title}") {
			Placements = [CommandPlacement.KnownPlacements.HelpMenu.WithInsertPosition(insertBefore: "Separator2").WithPriority(10)],
			ItemId = "Walkthroughs",
			Icon = "KnownMonikers.HelpTableOfContents",
		};

		protected override void Run(IClientContext context) => WalkthroughPad.Show(null);
	}
}
