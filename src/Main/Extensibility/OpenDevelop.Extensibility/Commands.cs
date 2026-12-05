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
			/// <summary>The Tools menu.</summary>
			public static CommandPlacement ToolsMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Tools");
		}
	}

	/// <summary>The context a command was invoked in.</summary>
	public interface IClientContext
	{
		/// <summary>The full path of the active document, or <c>null</c> when no document is active.</summary>
		Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken);
	}
}
