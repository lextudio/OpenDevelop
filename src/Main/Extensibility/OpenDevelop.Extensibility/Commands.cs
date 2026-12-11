using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;
using System.Diagnostics.CodeAnalysis;

namespace OpenDevelop.Extensibility.Commands
{
	/// <summary>A command's state, as VisualStudio.Extensibility's <c>ICommand</c>; implemented by <see cref="Command"/>.</summary>
	public interface ICommand
	{
		bool IsVisible { get; }

		void SetVisibilityState(bool? visible);
	}

	/// <summary>A command that runs, as VisualStudio.Extensibility's <c>IExecutableCommand</c>; implemented by <see cref="Command"/>.</summary>
	public interface IExecutableCommand : ICommand
	{
		bool IsEnabled { get; }

		void SetEnabledState(bool? enabled);

		Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken);
	}

	/// <summary>
	/// A command contributed by an extension. Mark the class with <see cref="ContributionAttribute"/>.
	/// <see cref="ExecuteCommandAsync"/> runs on a background thread; the IDE's UI is reached only through the API.
	/// </summary>
	public abstract class Command : ExtensionPart, IExecutableCommand
	{
		/// <summary>How the command is shown: its name and where it is placed.</summary>
		public abstract CommandConfiguration CommandConfiguration { get; }

		/// <summary>Runs the command.</summary>
		public abstract Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken);

		bool? enabledState;
		bool? visibleState;
		readonly object stateGate = new object();
		Task pendingState = Task.CompletedTask;

		/// <summary>
		/// The enabled state set by <see cref="SetEnabledState"/>; true while none is set, when the command's
		/// <see cref="CommandConfiguration.EnabledWhen"/> decides.
		/// </summary>
		public bool IsEnabled => enabledState ?? true;

		/// <summary>
		/// Enables or disables the command in every menu, toolbar and shortcut, overriding
		/// <see cref="CommandConfiguration.EnabledWhen"/>; null goes back to that constraint (enabled when there is none).
		/// </summary>
		public void SetEnabledState(bool? enabled)
		{
			enabledState = enabled;
			ReportState(CommandState.Enabled, enabled);
		}

		/// <summary>
		/// The visibility set by <see cref="SetVisibilityState"/>; true while none is set, when the command's
		/// <see cref="CommandConfiguration.VisibleWhen"/> decides.
		/// </summary>
		public bool IsVisible => visibleState ?? true;

		/// <summary>
		/// Shows or hides the command in every menu and toolbar, overriding <see cref="CommandConfiguration.VisibleWhen"/>;
		/// null goes back to that constraint (visible when there is none).
		/// </summary>
		public void SetVisibilityState(bool? visible)
		{
			visibleState = visible;
			ReportState(CommandState.Visible, visible);
		}

		/// <summary>The key the IDE keeps the command's states under: its type's full name.</summary>
		internal virtual string StateKey => GetType().FullName!;

		/// <summary>
		/// Tells the IDE a state the command set. The calls are sent one after another, so the IDE ends with the last
		/// value; a command the host has not attached yet keeps the state to itself.
		/// </summary>
		private protected void ReportState(CommandState state, bool? value)
		{
			OpenDevelopExtensibility? extensibility = TryGetExtensibility();
			if (extensibility == null)
				return;
			string commandType = StateKey;
			lock (stateGate) {
				pendingState = pendingState.ContinueWith(
					_ => extensibility.Host.SetCommandStateAsync(commandType, state, value, CancellationToken.None),
					CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
				// A failure (the IDE gone, say) must not stop the next state from being sent.
				pendingState = pendingState.ContinueWith(_ => { }, TaskScheduler.Default);
			}
		}
	}

	/// <summary>
	/// A command with a checked state, shown as a check box in menus and toolbars. Set <see cref="IsChecked"/> (from
	/// <see cref="Command.ExecuteCommandAsync"/>, typically) to change it.
	/// </summary>
	public abstract class ToggleCommand : Command
	{
		bool isChecked;

		/// <summary>Whether the command is checked; setting it updates its menu and toolbar check boxes.</summary>
		public bool IsChecked {
			get => isChecked;
			set {
				isChecked = value;
				ReportState(CommandState.Checked, value);
			}
		}
	}

	/// <summary>How a command shows its <see cref="CommandConfiguration.Icon"/> (VS's IconSettings).</summary>
	public enum IconSettings
	{
		/// <summary>No icon: a toolbar button shows the display name.</summary>
		None,

		/// <summary>The icon alone on a toolbar, beside the label in a menu (the default).</summary>
		IconOnly,

		/// <summary>The icon and the display name, on toolbars too.</summary>
		IconAndText,
	}

	/// <summary>Flags of a command, as VS's CommandFlags.</summary>
	[Flags]
	public enum CommandFlags
	{
		/// <summary>No flags.</summary>
		None = 0,
		/// <summary>The command can be selected (VS uses it for selectable list items; OpenDevelop shows it as usual).</summary>
		CanSelect = 1,
		/// <summary>The command has a checked state: it is shown as a check box. A <see cref="ToggleCommand"/> has it implicitly.</summary>
		CanToggle = 2,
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
		/// Whether the command is disabled while it runs, as VisualStudio.Extensibility's <c>DisableDuringExecution</c>:
		/// invoking it again before its <c>ExecuteCommandAsync</c> has finished does nothing.
		/// </summary>
		public bool DisableDuringExecution { get; init; }

		/// <summary>
		/// The command's default keyboard shortcut: the same as <see cref="Shortcuts"/> with one entry. Set one of the two, not both.
		/// </summary>
		public CommandShortcut? Shortcut { get; init; }

		/// <summary>
		/// The command's default keyboard shortcuts, as VisualStudio.Extensibility's <c>Shortcuts</c>: each one runs it, and its menu item shows the
		/// first. The user can change them under Tools &gt; Options &gt; Keyboard Shortcuts, like any other command's.
		/// </summary>
		public IReadOnlyList<CommandShortcut> Shortcuts { get; init; } = Array.Empty<CommandShortcut>();

		/// <summary>The shortcuts the command has: <see cref="Shortcuts"/>, else <see cref="Shortcut"/>.</summary>
		/// <exception cref="InvalidOperationException">Both are set.</exception>
		public IReadOnlyList<CommandShortcut> EffectiveShortcuts {
			get {
				if (Shortcut != null && Shortcuts.Count > 0)
					throw new InvalidOperationException($"The command \"{DisplayName}\" sets both Shortcut and Shortcuts; set one of them.");
				return Shortcut != null ? new[] { Shortcut } : Shortcuts;
			}
		}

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

		/// <summary>
		/// The image shown next to the label (VS's Icon): one of <see cref="ImageMoniker.KnownValues"/>, or an IDE image
		/// resource by name, for example <c>Icons.16x16.Find</c>.
		/// </summary>
		public ImageMoniker? Icon { get; init; }

		/// <summary>
		/// The text of the command's tooltip, as VisualStudio.Extensibility's <c>TooltipText</c>: a toolbar button shows it in
		/// place of <see cref="DisplayName"/>, a menu item as its tooltip.
		/// </summary>
		public string? TooltipText { get; init; }

		/// <summary>What the command does (VS's Description); the tooltip when <see cref="TooltipText"/> is not set.</summary>
		public string? Description { get; init; }

		/// <summary>How the <see cref="Icon"/> is shown (VS's IconSettings).</summary>
		public IconSettings IconSettings { get; init; } = IconSettings.IconOnly;

		/// <summary>
		/// The command's flags, as VisualStudio.Extensibility's <c>Flags</c>: <see cref="CommandFlags.CanToggle"/> shows it as a
		/// check box (a <see cref="ToggleCommand"/> is one without it).
		/// </summary>
		public CommandFlags Flags { get; init; }

		/// <summary>
		/// The id of the command's items, which other extensions name in <see cref="InsertBefore"/> and
		/// <see cref="InsertAfter"/>; the command's full type name when null. An OpenDevelop addition, for a command whose items
		/// had an id before it was an extension command.
		/// </summary>
		public string? ItemId { get; init; }

		/// <summary>Whether a separator line comes before the command in each menu or toolbar it is placed in.</summary>
		public bool SeparatorBefore { get; init; }

		/// <summary>
		/// Where the command comes among the extension's commands in a menu or toolbar: lower first, then by type name. Use it to
		/// group commands under <see cref="SeparatorBefore"/> lines.
		/// </summary>
		public int Order { get; init; }

		/// <summary>
		/// The id of an IDE item the command comes before in each menu (not toolbar) it is placed in (such as
		/// <c>SearchSeparator</c>, the line under the Search menu's find commands); otherwise it goes after the IDE's items.
		/// A placement's own <see cref="CommandPlacement.WithInsertPosition"/> replaces it there, and is how a command is
		/// positioned on a toolbar.
		/// </summary>
		public string? InsertBefore { get; init; }

		/// <summary>
		/// The id of an IDE item the command comes after in each menu (not toolbar) it is placed in; a placement's own
		/// <see cref="CommandPlacement.WithInsertPosition"/> replaces it there.
		/// </summary>
		public string? InsertAfter { get; init; }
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

		/// <summary>
		/// When the shortcut runs the command, beside the command's own <c>EnabledWhen</c>: null for always. While it does not hold, the
		/// key is free for other commands. A shortcut the user sets in the options replaces this one and has no constraint.
		/// </summary>
		public ActivationConstraint? ActivationConstraint { get; init; }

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

		CommandPlacement(CommandPlacement parent, string id, string displayName)
		{
			Parent = parent;
			SubmenuId = id;
			SubmenuDisplayName = displayName;
			AddInTreePath = parent.AddInTreePath + "/" + id;
		}

		CommandPlacement(CommandPlacement other)
		{
			Parent = other.Parent;
			SubmenuId = other.SubmenuId;
			SubmenuDisplayName = other.SubmenuDisplayName;
			AddInTreePath = other.AddInTreePath;
			IsToolBar = other.IsToolBar;
			SubmenuInsertBefore = other.SubmenuInsertBefore;
			SubmenuInsertAfter = other.SubmenuInsertAfter;
			SubmenuVisibleWhen = other.SubmenuVisibleWhen;
			SubmenuOrder = other.SubmenuOrder;
			SubmenuSeparatorBefore = other.SubmenuSeparatorBefore;
			DropDownIcon = other.DropDownIcon;
			InsertBefore = other.InsertBefore;
			InsertAfter = other.InsertAfter;
			Priority = other.Priority;
			VisibleWhen = other.VisibleWhen;
		}

		/// <summary>
		/// This placement, shown only while <paramref name="visibleWhen"/> holds, beside the command's own
		/// <see cref="CommandConfiguration.VisibleWhen"/>: a command can be hidden on a toolbar and only disabled in a menu.
		/// </summary>
		public CommandPlacement WithVisibleWhen(ActivationConstraint visibleWhen)
			=> new CommandPlacement(this) { VisibleWhen = visibleWhen ?? throw new ArgumentNullException(nameof(visibleWhen)) };

		/// <summary>When this placement is shown (<see cref="WithVisibleWhen"/>); null for whenever the command is visible.</summary>
		public ActivationConstraint? VisibleWhen { get; private init; }

		/// <summary>
		/// This placement, with where an item placed in it comes among the extension's own items there: lower first, as VS's
		/// <c>WithPriority</c>. It replaces the command's <see cref="CommandConfiguration.Order"/> in this placement only.
		/// </summary>
		public CommandPlacement WithPriority(ushort priority) => new CommandPlacement(this) { Priority = priority };

		/// <summary>Set by <see cref="WithPriority"/>; null when the command's own order holds.</summary>
		public ushort? Priority { get; private init; }

		/// <summary>
		/// A menu or toolbar the IDE or another extension builds from the AddInTree path <paramref name="addInTreePath"/>, for
		/// one that <see cref="KnownPlacements"/> does not name. An OpenDevelop addition (VS names such a menu by GUID and id).
		/// </summary>
		public static CommandPlacement AtPath(string addInTreePath, bool isToolBar = false)
		{
			if (string.IsNullOrEmpty(addInTreePath) || addInTreePath[0] != '/' || addInTreePath[^1] == '/')
				throw new ArgumentException("An AddInTree path starts with '/' and names a menu or toolbar: " + addInTreePath, nameof(addInTreePath));
			return new CommandPlacement(addInTreePath, isToolBar);
		}

		/// <summary>
		/// This placement, with where an item placed in it goes among the items already there: before the item with id
		/// <paramref name="insertBefore"/>, after the item with id <paramref name="insertAfter"/>, or between the two. It holds
		/// in this placement only, a toolbar as well as a menu, and replaces the command's
		/// <see cref="CommandConfiguration.InsertBefore"/> and <see cref="CommandConfiguration.InsertAfter"/> there. The ids are
		/// the IDE's item ids, or another extension's command type names (an extension command's id is its full type name).
		/// </summary>
		/// <param name="insertBefore">The id of the item the placed item comes before.</param>
		/// <param name="insertAfter">The id of the item the placed item comes after.</param>
		public CommandPlacement WithInsertPosition(string? insertBefore = null, string? insertAfter = null)
		{
			if (string.IsNullOrEmpty(insertBefore) && string.IsNullOrEmpty(insertAfter))
				throw new ArgumentException("An insert position needs insertBefore, insertAfter or both.");
			return new CommandPlacement(this) { InsertBefore = insertBefore, InsertAfter = insertAfter };
		}

		/// <summary>Set by <see cref="WithInsertPosition"/>: the id of the item an item placed here comes before.</summary>
		public string? InsertBefore { get; private init; }

		/// <summary>Set by <see cref="WithInsertPosition"/>: the id of the item an item placed here comes after.</summary>
		public string? InsertAfter { get; private init; }

		/// <summary>Whether <see cref="WithInsertPosition"/> gave this placement its own insert position.</summary>
		public bool HasInsertPosition => !string.IsNullOrEmpty(InsertBefore) || !string.IsNullOrEmpty(InsertAfter);

		static void CheckId(string id, string what)
		{
			if (string.IsNullOrEmpty(id) || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '.' && c != '_'))
				throw new ArgumentException("A " + what + " id is letters, digits, '.' and '_': " + id, nameof(id));
		}

		/// <summary>
		/// A submenu of <paramref name="parent"/>, created by the first command placed in it: every command placed in a
		/// submenu with the same <paramref name="id"/> shares it. The submenu is labelled with the
		/// <paramref name="displayName"/> of its first placement.
		/// </summary>
		/// <param name="parent">A menu (not a toolbar), or another submenu.</param>
		/// <param name="id">The submenu's id within its parent, letters, digits, '.' and '_'.</param>
		/// <param name="displayName">The submenu's label.</param>
		/// <param name="insertBefore">The id of an IDE item the submenu comes before in its parent.</param>
		/// <param name="insertAfter">The id of an IDE item the submenu comes after in its parent.</param>
		/// <param name="visibleWhen">When set, the submenu and everything in it are hidden while the constraint is false.</param>
		/// <param name="order">Its place among the extension's own items in its parent, sorted with their
		/// <see cref="CommandConfiguration.Order"/> (lower first).</param>
		/// <param name="separatorBefore">Whether a separator line comes before the submenu in its parent.</param>
		public static CommandPlacement Submenu(CommandPlacement parent, string id, string displayName, string? insertBefore = null, string? insertAfter = null,
			ActivationConstraint? visibleWhen = null, int order = 0, bool separatorBefore = false)
		{
			if (parent == null)
				throw new ArgumentNullException(nameof(parent));
			if (parent.IsToolBar)
				throw new ArgumentException("A toolbar has no submenus.", nameof(parent));
			CheckId(id, "submenu");
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A submenu needs a label.", nameof(displayName));
			return new CommandPlacement(parent, id, displayName) {
				SubmenuInsertBefore = insertBefore, SubmenuInsertAfter = insertAfter, SubmenuVisibleWhen = visibleWhen,
				SubmenuOrder = order, SubmenuSeparatorBefore = separatorBefore,
			};
		}

		/// <summary>
		/// A context menu the extension owns and shows itself, such as the right-click menu of its own designer view: its
		/// content is whatever the extension places in it, in <see cref="CommandConfiguration.Order"/>. Like the menus of
		/// VisualStudio.Extensibility it is not an extension point for other extensions, so qualify <paramref name="id"/>
		/// with the extension's id. An in-process extension shows it through the IDE's menu service with
		/// <see cref="AddInTreePath"/>.
		/// </summary>
		/// <param name="id">The menu's id, letters, digits, '.' and '_', such as <c>FormsDesigner.SelectionMenu</c>.</param>
		public static CommandPlacement ContextMenu(string id)
		{
			CheckId(id, "context menu");
			return new CommandPlacement(OwnedContextMenusPath + "/" + id);
		}

		/// <summary>
		/// A drop-down button on <paramref name="toolBar"/>, created by the first item placed in it: a menu whose items show when
		/// the button is clicked.
		/// </summary>
		/// <param name="toolBar">A toolbar placement.</param>
		/// <param name="id">The button's id within the toolbar, letters, digits, '.' and '_'.</param>
		/// <param name="toolTip">The button's tooltip.</param>
		/// <param name="icon">The name of an IDE image resource shown on the button.</param>
		/// <param name="order">Its place among the extension's own items on the toolbar.</param>
		/// <param name="separatorBefore">Whether a separator comes before the button.</param>
		public static CommandPlacement ToolBarDropDown(CommandPlacement toolBar, string id, string toolTip, ImageMoniker icon, int order = 0, bool separatorBefore = false)
		{
			if (toolBar == null)
				throw new ArgumentNullException(nameof(toolBar));
			if (!toolBar.IsToolBar)
				throw new ArgumentException("A drop-down button goes on a toolbar: " + toolBar.AddInTreePath, nameof(toolBar));
			CheckId(id, "drop-down button");
			if (string.IsNullOrWhiteSpace(toolTip))
				throw new ArgumentException("A drop-down button needs a tooltip.", nameof(toolTip));
			if (string.IsNullOrWhiteSpace(icon))
				throw new ArgumentException("A drop-down button needs an icon.", nameof(icon));
			return new CommandPlacement(toolBar, id, toolTip) {
				SubmenuOrder = order, SubmenuSeparatorBefore = separatorBefore, DropDownIcon = icon,
			};
		}

		/// <summary>For a <see cref="ToolBarDropDown"/>: the button's icon; null for a <see cref="Submenu"/>.</summary>
		public ImageMoniker? DropDownIcon { get; private init; }

		/// <summary>Where the IDE keeps the menus of <see cref="ContextMenu"/>.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public const string OwnedContextMenusPath = "/OpenDevelop/Extensibility/ContextMenus";

		/// <summary>
		/// A toolbar of the main window, created by the first command placed on it when the IDE does not have one with that
		/// <paramref name="id"/> (such as <c>Search</c>); the IDE's own are <see cref="KnownPlacements.StandardToolBar"/> and others.
		/// </summary>
		/// <param name="id">The toolbar's id, letters, digits, '.' and '_'.</param>
		public static CommandPlacement ToolBar(string id)
		{
			if (string.IsNullOrEmpty(id) || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '.' && c != '_'))
				throw new ArgumentException("A toolbar id is letters, digits, '.' and '_': " + id, nameof(id));
			return new CommandPlacement("/SharpDevelop/Workbench/ToolBar/" + id, isToolBar: true);
		}

		/// <summary>
		/// The toolbar of a pad that builds it from the AddInTree path <c>/SharpDevelop/Pads/{padId}/ToolBar</c>, such as one
		/// an extension's own <see cref="HostContributionKind.Pad"/> creates with the IDE's <c>ToolBarService</c>.
		/// </summary>
		/// <param name="padId">The pad's toolbar id, letters, digits, '.' and '_'.</param>
		public static CommandPlacement PadToolBar(string padId)
		{
			if (string.IsNullOrEmpty(padId) || padId.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '.' && c != '_'))
				throw new ArgumentException("A pad toolbar id is letters, digits, '.' and '_': " + padId, nameof(padId));
			return new CommandPlacement("/SharpDevelop/Pads/" + padId + "/ToolBar", isToolBar: true);
		}

		/// <summary>
		/// The toolbar an extension tool window shows on one edge (<see cref="ToolWindows.ToolWindowToolbar.Placement"/>):
		/// <c>/SharpDevelop/Pads/{padId}/ToolBar</c> for the top edge, else <c>.../LeftToolBar</c>, <c>.../RightToolBar</c>
		/// or <c>.../BottomToolBar</c>.
		/// </summary>
		public static CommandPlacement PadToolBar(string padId, ToolWindows.ToolbarPlacement placement)
		{
			if (placement == ToolWindows.ToolbarPlacement.Top)
				return PadToolBar(padId);
			if (!Enum.IsDefined(placement))
				throw new ArgumentOutOfRangeException(nameof(placement));
			string top = PadToolBar(padId).AddInTreePath;
			return new CommandPlacement(top[..^"ToolBar".Length] + placement + "ToolBar", isToolBar: true);
		}

		/// <summary>For a <see cref="Submenu"/>: the menu it is in; otherwise <c>null</c>.</summary>
		public CommandPlacement? Parent { get; }

		/// <summary>For a <see cref="Submenu"/>: its id within <see cref="Parent"/>.</summary>
		public string? SubmenuId { get; }

		/// <summary>For a <see cref="Submenu"/>: its label.</summary>
		public string? SubmenuDisplayName { get; }

		/// <summary>For a <see cref="Submenu"/>: the IDE item it comes before in its parent.</summary>
		public string? SubmenuInsertBefore { get; private init; }

		/// <summary>For a <see cref="Submenu"/>: the IDE item it comes after in its parent.</summary>
		public string? SubmenuInsertAfter { get; private init; }

		/// <summary>For a <see cref="Submenu"/>: when it is shown.</summary>
		public ActivationConstraint? SubmenuVisibleWhen { get; private init; }

		/// <summary>For a <see cref="Submenu"/>: its order among the extension's items in its parent.</summary>
		public int SubmenuOrder { get; private init; }

		/// <summary>For a <see cref="Submenu"/>: whether a separator comes before it.</summary>
		public bool SubmenuSeparatorBefore { get; private init; }

		/// <summary>The AddInTree path this placement stands for.</summary>
		public string AddInTreePath { get; }

		/// <summary>
		/// Whether the placement is a toolbar: the command is a button showing its <see cref="CommandConfiguration.Icon"/>
		/// (required) with its display name as the tooltip.
		/// </summary>
		public bool IsToolBar { get; }

		public static class KnownPlacements
		{
			/// <summary>The main menu bar itself: a <see cref="Submenu"/> of it is a top-level menu.</summary>
			public static CommandPlacement MainMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu");

			/// <summary>The File menu.</summary>
			public static CommandPlacement FileMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/File");

			/// <summary>File &gt; Open.</summary>
			public static CommandPlacement FileOpenMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/File/Open");

			/// <summary>The context menu of a module in the debugger's Loaded Modules pad; the selected path is the module's file.</summary>
			public static CommandPlacement DebuggerModuleContextMenu { get; } = new CommandPlacement("/SharpDevelop/Services/DebuggerService/ModuleContextMenu");

			/// <summary>The Edit menu.</summary>
			public static CommandPlacement EditMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Edit");

			/// <summary>Edit &gt; Format.</summary>
			public static CommandPlacement EditFormatMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Edit/Format");
			public static CommandPlacement EditInsertMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Edit/Insert");
			public static CommandPlacement DebugMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Debug");
			/// <summary>The toolbar of the Breakpoints pad, where the IDE puts its bookmark navigation.</summary>
			public static CommandPlacement BreakpointsPadToolBar { get; } = new CommandPlacement("/SharpDevelop/Pads/BreakpointPad/Toolbar", isToolBar: true);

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

			/// <summary>The Search menu.</summary>
			public static CommandPlacement SearchMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Search");

			/// <summary>The Help menu.</summary>
			public static CommandPlacement HelpMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Help");

			/// <summary>The text editor's context menu.</summary>
			public static CommandPlacement EditorContextMenu { get; } = new CommandPlacement("/SharpDevelop/ViewContent/AvalonEdit/ContextMenu");

			/// <summary>The context menu items every text editor shares (comment, indent, refactoring entries); the AvalonEdit
			/// context menu includes them.</summary>
			public static CommandPlacement TextEditorContextMenu { get; } = new CommandPlacement("/SharpDevelop/ViewContent/TextEditor/ContextMenu");

			/// <summary>The context menu of a document tab.</summary>
			public static CommandPlacement DocumentTabContextMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/OpenFileTab/ContextMenu");

			/// <summary>The Solution Explorer context menu of a file.</summary>
			public static CommandPlacement SolutionExplorerFileContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/FileNode");

			/// <summary>The Solution Explorer context menu of a project.</summary>
			public static CommandPlacement SolutionExplorerProjectContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ProjectNode");

			/// <summary>The Solution Explorer context menu of a folder.</summary>
			public static CommandPlacement SolutionExplorerFolderContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/FolderNode");

			/// <summary>The context menu of a project's Packages folder in Solution Explorer.</summary>
			public static CommandPlacement SolutionExplorerPackagesFolderContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/PackagesFolderNode");

			/// <summary>The context menu of a package reference in Solution Explorer.</summary>
			public static CommandPlacement SolutionExplorerPackageReferenceContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/PackageReferenceNode");

			/// <summary>The Solution Explorer context menu of the solution.</summary>
			public static CommandPlacement SolutionExplorerSolutionContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/SolutionNode");

			/// <summary>
			/// The Unit Tests pad's context menu of the selected tests (present when the unit testing add-in is). The command's
			/// context has no selected path: an in-process extension reads the selection from the pad.
			/// </summary>
			public static CommandPlacement UnitTestsContextMenu { get; } = new CommandPlacement("/SharpDevelop/Pads/UnitTestsPad/CommonTestCommands");

			/// <summary>The Unit Tests pad's toolbar. Its commands act on the pad's selection, as the context menu's do.</summary>
			public static CommandPlacement UnitTestsToolBar { get; } = new CommandPlacement("/SharpDevelop/Pads/UnitTestsPad/Toolbar", isToolBar: true);

			/// <summary>Analysis &gt; Test, the unit testing commands for the solution and the current project.</summary>
			public static CommandPlacement TestMenu { get; } = new CommandPlacement("/SharpDevelop/Workbench/MainMenu/Analysis/Test");

			/// <summary>The context menu of a code entity (a class or member) in the text editor and the class browser.</summary>
			public static CommandPlacement EntityContextMenu { get; } = new CommandPlacement("/SharpDevelop/EntityContextMenu");
		}
	}

	/// <summary>Helpers over <see cref="IClientContext"/>, as VisualStudio.Extensibility's ExtensionMethods.</summary>
	public static class ClientContextExtensions
	{
		/// <summary>The active document as a <c>file:</c> URI, or null when no document is active.</summary>
		public static async Task<Uri?> GetActiveDocumentUriAsync(this IClientContext context, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(context);
			string? path = await context.GetActiveDocumentPathAsync(cancellationToken).ConfigureAwait(false);
			return string.IsNullOrEmpty(path) ? null : new Uri(path, UriKind.Absolute);
		}
	}

	/// <summary>
	/// The context a command runs in, captured when it was invoked, as VisualStudio.Extensibility's <c>ClientContext</c>:
	/// the active document and the selected item, looked up by <see cref="ClientContextKey.Shell"/> keys through
	/// <see cref="IClientContext"/>.
	/// </summary>
	public sealed class ClientContext : IClientContext
	{
		readonly string? activeDocumentPath;
		readonly string? selectedPath;
		readonly OpenDevelopExtensibility? extensibility;

		/// <summary>A context with the IDE's API areas too, as the host creates it.</summary>
		public ClientContext(string? activeDocumentPath, string? selectedPath, OpenDevelopExtensibility? extensibility)
			: this(activeDocumentPath, selectedPath)
		{
			this.extensibility = extensibility;
		}

		/// <inheritdoc/>
		public OpenDevelopExtensibility Extensibility
			=> extensibility ?? throw new InvalidOperationException("This client context was created without the IDE's API areas.");

		/// <summary>A context with the given active document and selected item (null when there is none).</summary>
		public ClientContext(string? activeDocumentPath, string? selectedPath)
		{
			this.activeDocumentPath = activeDocumentPath;
			this.selectedPath = selectedPath;
		}

		public Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(activeDocumentPath);

		public Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult(selectedPath);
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

		/// <summary>
		/// The entry point to the IDE's API areas (VS's <c>ClientContext.Extensibility</c>), for code that gets only the
		/// context. The contexts the IDE passes have it; one created without it throws.
		/// </summary>
		OpenDevelopExtensibility Extensibility => throw new InvalidOperationException("This client context was created without the IDE's API areas.");

		/// <summary>
		/// The value of a <see cref="ClientContextKey"/> captured when the command was invoked, as VisualStudio.Extensibility's
		/// <c>IClientContext.TryGetValue</c>: the <see cref="ClientContextKey.Shell"/> path keys (as text, empty when there is
		/// none). False for a key the context does not carry.
		/// </summary>
		bool TryGetValue(string key, out object? value)
		{
			value = null;
			Task<string?> active = GetActiveDocumentPathAsync(CancellationToken.None);
			Task<string?> selected = GetSelectedPathAsync(CancellationToken.None);
			// The IDE captures the paths when the command is invoked; a context that would have to wait has no values here.
			if (!active.IsCompletedSuccessfully || !selected.IsCompletedSuccessfully)
				return false;
			string selection = selected.Result ?? string.Empty;
			switch (key) {
				case var _ when key == ClientContextKey.Shell.ActiveEditorFileName.Name:
					value = active.Result ?? string.Empty;
					return true;
				case var _ when key == ClientContextKey.Shell.ActiveSelectionPath.Name:
					value = selection;
					return true;
				case var _ when key == ClientContextKey.Shell.ActiveSelectionFileName.Name:
					value = selection.Length == 0 ? selection : System.IO.Path.GetFileName(selection);
					return true;
				case var _ when key == ClientContextKey.Shell.ActiveSelectionUri.Name:
					value = selection.Length == 0 || !System.IO.Path.IsPathRooted(selection) ? selection : new Uri(selection, UriKind.Absolute).AbsoluteUri;
					return true;
				default:
					return false;
			}
		}

		/// <summary>The value of <paramref name="key"/>, as VisualStudio.Extensibility's <c>IClientContext</c> indexer.</summary>
		/// <exception cref="KeyNotFoundException">The context does not carry <paramref name="key"/>.</exception>
		object? this[string key] => TryGetValue(key, out object? value) ? value : throw new KeyNotFoundException("The client context has no value for " + key + ".");

		/// <summary>
		/// Every <see cref="ClientContextKey.Shell"/> value the context carries, by key (VS's ClientContext.AsDictionary);
		/// empty when the context would have to wait for its values.
		/// </summary>
		IReadOnlyDictionary<string, object?> AsDictionary()
		{
			var values = new Dictionary<string, object?>(StringComparer.Ordinal);
			foreach (string key in new[] {
				ClientContextKey.Shell.ActiveEditorFileName, ClientContextKey.Shell.ActiveViewType, ClientContextKey.Shell.ActiveEditorContentType,
				ClientContextKey.Shell.ActiveSelectionPath, ClientContextKey.Shell.ActiveSelectionFileName, ClientContextKey.Shell.ActiveSelectionUri,
				ClientContextKey.Shell.TextEditorActive,
			}) {
				if (TryGetValue(key, out object? value))
					values[key] = value;
			}
			return values;
		}
	}
}

namespace OpenDevelop.Extensibility.Commands
{
	/// <summary>
	/// A menu an extension contributes, as VisualStudio.Extensibility's <c>MenuConfiguration</c>: declare it as a
	/// [Contribution] static property. It is placed in IDE menus by <see cref="Placements"/> and lists its
	/// <see cref="Children"/> in order, so the commands in it need no placement of their own.
	/// </summary>
	public sealed class MenuConfiguration
	{
		public MenuConfiguration(string displayName)
		{
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A menu needs a label.", nameof(displayName));
			DisplayName = displayName;
		}

		/// <summary>The menu's label.</summary>
		public string DisplayName { get; }

		/// <summary>The menus it appears in (not toolbars); a top-level menu is placed in <see cref="CommandPlacement.KnownPlacements.MainMenu"/>.</summary>
		public IReadOnlyList<CommandPlacement> Placements { get; init; } = Array.Empty<CommandPlacement>();

		/// <summary>What the menu holds, in order.</summary>
		public IReadOnlyList<MenuChild> Children { get; init; } = Array.Empty<MenuChild>();

		/// <summary>When set, the menu and everything in it are hidden while the constraint is false.</summary>
		public ActivationConstraint? VisibleWhen { get; init; }

		/// <summary>The id of an IDE item the menu comes before in each placement without its own
		/// <see cref="CommandPlacement.WithInsertPosition"/>.</summary>
		public string? InsertBefore { get; init; }

		/// <summary>The id of an IDE item the menu comes after in each placement without its own
		/// <see cref="CommandPlacement.WithInsertPosition"/>.</summary>
		public string? InsertAfter { get; init; }

		/// <summary>Its place among the extension's own items in each placement, sorted with their <see cref="CommandConfiguration.Order"/>.</summary>
		public int Order { get; init; }
	}

	/// <summary>
	/// A toolbar of the main window an extension contributes, as VisualStudio.Extensibility's <c>ToolbarConfiguration</c>:
	/// declare it as a [Contribution] static property; it lists its <see cref="Children"/> in order. Every command on it
	/// needs an <see cref="CommandConfiguration.Icon"/>.
	/// </summary>
	public sealed class ToolbarConfiguration
	{
		public ToolbarConfiguration(string displayName)
		{
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A toolbar needs a name.", nameof(displayName));
			DisplayName = displayName;
		}

		/// <summary>The toolbar's name.</summary>
		public string DisplayName { get; }

		/// <summary>What the toolbar holds, in order: commands, separators and groups (no submenus).</summary>
		public IReadOnlyList<MenuChild> Children { get; init; } = Array.Empty<MenuChild>();
	}

	/// <summary>What a child of a <see cref="MenuChild"/> list is.</summary>
	public enum MenuChildKind
	{
		Command,
		Separator,
		Menu,
		Group,
	}

	/// <summary>
	/// One child of a <see cref="MenuConfiguration"/> or <see cref="ToolbarConfiguration"/>, as VisualStudio.Extensibility's
	/// <c>MenuChild</c> and <c>ToolbarChild</c>: a command, a separator, a submenu, or a group (items set apart from their
	/// neighbours by separators).
	/// </summary>
	public sealed class MenuChild
	{
		MenuChild(MenuChildKind kind, Type? commandType = null, MenuConfiguration? menu = null, IReadOnlyList<MenuChild>? children = null)
		{
			Kind = kind;
			CommandType = commandType;
			Submenu = menu;
			Children = children ?? Array.Empty<MenuChild>();
		}

		public MenuChildKind Kind { get; }

		/// <summary>For <see cref="MenuChildKind.Command"/>: the [Contribution] command of the same extension.</summary>
		public Type? CommandType { get; }

		/// <summary>For <see cref="MenuChildKind.Menu"/>: the submenu.</summary>
		public MenuConfiguration? Submenu { get; }

		/// <summary>For <see cref="MenuChildKind.Group"/>: its children.</summary>
		public IReadOnlyList<MenuChild> Children { get; }

		/// <summary>The command <typeparamref name="T"/>, a [Contribution] command of the same extension.</summary>
		public static MenuChild Command<T>() where T : Command => new MenuChild(MenuChildKind.Command, typeof(T));

		/// <summary>A separator line.</summary>
		public static MenuChild Separator { get; } = new MenuChild(MenuChildKind.Separator);

		/// <summary>A submenu (in a menu only).</summary>
		public static MenuChild Menu(MenuConfiguration menu) =>
			new MenuChild(MenuChildKind.Menu, menu: menu ?? throw new ArgumentNullException(nameof(menu)));

		/// <summary>Items set apart from what comes before and after them by separators.</summary>
		public static MenuChild Group(params MenuChild[] children)
		{
			if (children == null || children.Length == 0)
				throw new ArgumentException("A group needs children.", nameof(children));
			return new MenuChild(MenuChildKind.Group, children: (MenuChild[])children.Clone());
		}
	}
}
