using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Editor.Search;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace SearchAndReplace
{
	/// <summary>
	/// Search and replace across the solution (Find in Files) and AvalonEdit's search panel in the editor, written against
	/// OpenDevelop.Extensibility. It runs in the IDE's process: it searches the IDE's open documents and shows its results in
	/// the Search Results pad.
	/// </summary>
	[Contribution]
	public sealed class SearchAndReplaceExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.SearchAndReplace", new Version(1, 0), "SharpDevelop Team", "Search & Replace",
				"Implements the Search & Replace feature for the text editor"),
			RequiresInProcessHosting = true,
		};
	}

	/// <summary>
	/// At startup: gives the search engine the new API it shows results through, and loads the assembly so that DevFlow
	/// finds the <c>od.search.*</c> actions.
	/// </summary>
	[Contribution]
	public sealed class LoadSearchAndReplaceCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load Search and Replace") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			SearchManager.Extensibility = Extensibility;
			return Task.CompletedTask;
		}
	}
}
