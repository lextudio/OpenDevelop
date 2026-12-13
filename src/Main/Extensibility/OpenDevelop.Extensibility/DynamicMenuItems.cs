using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Commands
{
	/// <summary>
	/// An item a <see cref="DynamicCommandAnchor"/> shows for one opening of its menu
	/// (<see cref="DynamicCommandAnchor.CreateMenuItems"/>): a <see cref="DynamicMenuCommand"/>, a
	/// <see cref="DynamicSubmenu"/>, <see cref="Separator"/> or <see cref="CommandsAt"/>.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public abstract class DynamicMenuItem
	{
		private protected DynamicMenuItem()
		{
		}

		/// <summary>A separator line.</summary>
		public static DynamicMenuItem Separator { get; } = new DynamicMenuSeparator();

		/// <summary>The commands extensions placed in another menu, shown here for the same context.</summary>
		/// <param name="owner">An IDE object the commands are shown for instead of this menu's own, for an extension that works with the IDE's object model.</param>
		public static DynamicMenuItem CommandsAt(CommandPlacement menu, object? owner = null) => new DynamicMenuCommandsAt(menu, owner);
	}

	/// <summary>See <see cref="DynamicMenuItem.Separator"/>.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DynamicMenuSeparator : DynamicMenuItem
	{
		internal DynamicMenuSeparator()
		{
		}
	}

	/// <summary>See <see cref="DynamicMenuItem.CommandsAt"/>.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DynamicMenuCommandsAt : DynamicMenuItem
	{
		internal DynamicMenuCommandsAt(CommandPlacement menu, object? owner)
		{
			ArgumentNullException.ThrowIfNull(menu);
			if (menu.IsToolBar)
				throw new ArgumentException("Only a menu's commands can be shown in a menu.", nameof(menu));
			Menu = menu;
			Owner = owner;
		}

		public CommandPlacement Menu { get; }

		/// <summary>The object the commands are shown for; null for this menu's own.</summary>
		public object? Owner { get; }
	}

	/// <summary>An item that runs a callback.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DynamicMenuCommand : DynamicMenuItem
	{
		/// <param name="displayName">The item's text.</param>
		/// <param name="callback">Runs the item, off the UI thread, with the context its menu opened for.</param>
		public DynamicMenuCommand(string displayName, Func<IClientContext, CancellationToken, Task> callback)
		{
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
			Callback = callback ?? throw new ArgumentNullException(nameof(callback));
		}

		public string DisplayName { get; }
		public Func<IClientContext, CancellationToken, Task> Callback { get; }
		public string? TooltipText { get; init; }

		/// <summary>The image: one of <see cref="ImageMoniker.KnownValues"/>, or an IDE image resource by name, for example <c>Icons.16x16.Find</c>.</summary>
		public ImageMoniker? Icon { get; init; }

		/// <summary>The shortcut shown beside the text, for an item whose key is bound elsewhere; it binds nothing itself.</summary>
		public string? ShortcutText { get; init; }

		public bool IsEnabled { get; init; } = true;
		public bool IsChecked { get; init; }

		/// <summary>
		/// Secondary text drawn dimmed after the item's text, such as a test's duration. Shown by a <see cref="Editor.MenuCodeLens"/>'s
		/// menu.
		/// </summary>
		public string? DetailText { get; init; }

		/// <summary>
		/// A second action of the same item, drawn as a small button with its icon at the end of the row, such as debugging one
		/// test case where the item itself runs it. Shown by a <see cref="Editor.MenuCodeLens"/>'s menu; its own
		/// <see cref="Alternate"/> is ignored.
		/// </summary>
		public DynamicMenuCommand? Alternate { get; init; }
	}

	/// <summary>An item that opens a submenu.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class DynamicSubmenu : DynamicMenuItem
	{
		public DynamicSubmenu(string displayName, IEnumerable<DynamicMenuItem> items)
		{
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
			Items = (items ?? throw new ArgumentNullException(nameof(items))).ToArray();
		}

		public string DisplayName { get; }
		public IReadOnlyList<DynamicMenuItem> Items { get; }
		public string? TooltipText { get; init; }

		/// <summary>The image: one of <see cref="ImageMoniker.KnownValues"/>, or an IDE image resource by name, for example <c>Icons.16x16.Find</c>.</summary>
		public ImageMoniker? Icon { get; init; }
	}
}
