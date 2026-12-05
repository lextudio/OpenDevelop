using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Commands
{
	/// <summary>
	/// A command contributed by an extension. Mark the class with <see cref="ContributionAttribute"/>.
	/// <see cref="ExecuteCommandAsync"/> runs on a background thread; the IDE's UI is reached only through the API.
	/// </summary>
	public abstract class Command : ExtensionPart
	{
		/// <summary>How the command is shown: its name and where it is placed.</summary>
		public abstract CommandConfiguration CommandConfiguration { get; }

		/// <summary>Runs the command.</summary>
		public abstract Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken);
	}

	/// <summary>How a <see cref="Command"/> is shown.</summary>
	public sealed class CommandConfiguration
	{
		public CommandConfiguration(string displayName)
		{
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
		}

		/// <summary>The command's label.</summary>
		public string DisplayName { get; }

		/// <summary>Where the command appears.</summary>
		public IReadOnlyList<CommandPlacement> Placements { get; init; } = Array.Empty<CommandPlacement>();

		/// <summary>When set, the command is disabled while the constraint is false.</summary>
		public ActivationConstraint? EnabledWhen { get; init; }

		/// <summary>When set, the command is hidden while the constraint is false.</summary>
		public ActivationConstraint? VisibleWhen { get; init; }
	}

	/// <summary>A place in the IDE's menus where a command appears.</summary>
	public sealed class CommandPlacement
	{
		CommandPlacement(string addInTreePath)
		{
			AddInTreePath = addInTreePath;
		}

		/// <summary>The AddInTree path this placement stands for.</summary>
		public string AddInTreePath { get; }

		public static class KnownPlacements
		{
			/// <summary>The File menu.</summary>
			public static CommandPlacement FileMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/File");

			/// <summary>The Edit menu.</summary>
			public static CommandPlacement EditMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Edit");

			/// <summary>The View menu.</summary>
			public static CommandPlacement ViewMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/View");

			/// <summary>The Project menu.</summary>
			public static CommandPlacement ProjectMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Project");

			/// <summary>The Tools menu.</summary>
			public static CommandPlacement ToolsMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Tools");

			/// <summary>The Help menu.</summary>
			public static CommandPlacement HelpMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Help");

			/// <summary>The text editor's context menu.</summary>
			public static CommandPlacement EditorContextMenu { get; } = new CommandPlacement("/SharpDevelop/ViewContent/AvalonEdit/ContextMenu");

			/// <summary>The context menu of a document tab.</summary>
			public static CommandPlacement DocumentTabContextMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/OpenFileTab/ContextMenu");

			/// <summary>The Solution Explorer context menu of a file.</summary>
			public static CommandPlacement SolutionExplorerFileContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/FileNode");

			/// <summary>The Solution Explorer context menu of a project.</summary>
			public static CommandPlacement SolutionExplorerProjectContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ProjectNode");
		}
	}

	/// <summary>The context a command was invoked in.</summary>
	public interface IClientContext
	{
		/// <summary>The full path of the active document, or <c>null</c> when no document is active.</summary>
		Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken);

		/// <summary>
		/// The full path of the item the command was invoked on: the Solution Explorer node for its context menus, the
		/// editor's document for the editor's context menu, otherwise the active document; <c>null</c> when there is none.
		/// </summary>
		Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken);
	}
}
