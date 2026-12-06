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

		/// <summary>
		/// The command's default keyboard shortcut. The user can change it under Tools &gt; Options &gt; Keyboard Shortcuts,
		/// like any other command's.
		/// </summary>
		public CommandShortcut? Shortcut { get; init; }

		/// <summary>
		/// Whether the IDE runs the command once at startup when it opens no solution or file (as the Start Page does).
		/// The command's context then has no active document or selection.
		/// </summary>
		public bool RunWhenNothingIsLoaded { get; init; }

		/// <summary>
		/// Whether the IDE runs the command once at every startup, after its main window has rendered (whether or not a
		/// solution opens): an extension's activation, as a legacy add-in's <c>/SharpDevelop/Autostart</c> codon was. The
		/// command's context has no active document.
		/// </summary>
		public bool RunAtStartup { get; init; }

		/// <summary>The name of an IDE image resource shown next to the label, for example <c>Icons.16x16.Find</c>.</summary>
		public string? Icon { get; init; }
	}

	/// <summary>Modifier keys of a <see cref="CommandShortcut"/> stroke.</summary>
	[Flags]
	public enum ModifierKey
	{
		None = 0,
		Control = 1,
		Shift = 2,
		Alt = 4,
	}

	/// <summary>A keyboard shortcut: one key stroke, or a chord of two (<c>Ctrl+K, Ctrl+C</c>).</summary>
	public sealed class CommandShortcut
	{
		/// <param name="key">A key name as WPF's <c>Key</c> enumeration spells it: <c>R</c>, <c>F8</c>, <c>D1</c>, <c>OemPlus</c>.</param>
		public CommandShortcut(ModifierKey modifiers, string key)
		{
			Modifiers = modifiers;
			Key = CheckKey(key, nameof(key));
		}

		/// <summary>A chord: the first stroke, then the second.</summary>
		public CommandShortcut(ModifierKey modifiers, string key, ModifierKey secondModifiers, string secondKey)
			: this(modifiers, key)
		{
			SecondModifiers = secondModifiers;
			SecondKey = CheckKey(secondKey, nameof(secondKey));
		}

		public ModifierKey Modifiers { get; }

		public string Key { get; }

		public ModifierKey SecondModifiers { get; }

		/// <summary>The second stroke's key, or null for a single stroke.</summary>
		public string? SecondKey { get; }

		/// <summary>The form of the AddInTree <c>shortcut</c> attribute: <c>Control|Shift|R</c>, strokes separated by a comma.</summary>
		public override string ToString()
		{
			string first = Stroke(Modifiers, Key);
			return SecondKey is null ? first : first + ", " + Stroke(SecondModifiers, SecondKey);
		}

		static string Stroke(ModifierKey modifiers, string key)
		{
			var parts = new List<string>();
			foreach (ModifierKey modifier in new[] { ModifierKey.Control, ModifierKey.Shift, ModifierKey.Alt }) {
				if ((modifiers & modifier) != 0)
					parts.Add(modifier.ToString());
			}
			parts.Add(key);
			return string.Join("|", parts);
		}

		static string CheckKey(string key, string parameter)
		{
			if (string.IsNullOrEmpty(key))
				throw new ArgumentException("A shortcut needs a key.", parameter);
			foreach (char c in key) {
				if (!char.IsAsciiLetterOrDigit(c))
					throw new ArgumentException("A key is a WPF Key name such as R, F8 or OemPlus: " + key, parameter);
			}
			return key;
		}
	}

	/// <summary>A place in the IDE's menus or toolbars where a command appears.</summary>
	public sealed class CommandPlacement
	{
		CommandPlacement(string addInTreePath, bool isToolBar = false)
		{
			AddInTreePath = addInTreePath;
			IsToolBar = isToolBar;
		}

		/// <summary>The AddInTree path this placement stands for.</summary>
		public string AddInTreePath { get; }

		/// <summary>
		/// Whether the placement is a toolbar: the command is a button showing its <see cref="CommandConfiguration.Icon"/>
		/// (required) with its display name as the tooltip.
		/// </summary>
		public bool IsToolBar { get; }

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

			/// <summary>The Analysis menu.</summary>
			public static CommandPlacement AnalysisMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Analysis");

			/// <summary>The main window's Standard toolbar.</summary>
			public static CommandPlacement StandardToolBar { get; } = new CommandPlacement("/SharpDevelop/Workbench/ToolBar/Standard", isToolBar: true);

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

			/// <summary>The Solution Explorer context menu of a folder.</summary>
			public static CommandPlacement SolutionExplorerFolderContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/FolderNode");

			/// <summary>The Solution Explorer context menu of the solution.</summary>
			public static CommandPlacement SolutionExplorerSolutionContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/SolutionNode");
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
