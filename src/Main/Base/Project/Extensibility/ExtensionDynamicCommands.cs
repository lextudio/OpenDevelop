using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The commands extensions added at their dynamic command anchors (<c>DynamicCommandAnchor.AddCommand</c>), by anchor
	/// type full name, whether the extension runs in the IDE or in an add-in host process.
	/// </summary>
	public static class ExtensionDynamicCommands
	{
		static readonly ConcurrentDictionary<string, IReadOnlyList<DynamicCommandInfo>> anchors
			= new ConcurrentDictionary<string, IReadOnlyList<DynamicCommandInfo>>(StringComparer.Ordinal);

		/// <summary>The anchor's commands in display order; empty when it has none.</summary>
		public static IReadOnlyList<DynamicCommandInfo> Get(string anchorType)
			=> anchors.TryGetValue(anchorType, out var commands) ? commands : Array.Empty<DynamicCommandInfo>();

		/// <summary>Replaces the anchor's commands; an empty list removes the anchor.</summary>
		public static void Set(string anchorType, IReadOnlyList<DynamicCommandInfo> commands)
		{
			if (anchorType == null)
				throw new ArgumentNullException(nameof(anchorType));
			if (commands == null || commands.Count == 0)
				anchors.TryRemove(anchorType, out _);
			else
				anchors[anchorType] = commands.ToArray();
		}
	}

	/// <summary>
	/// The IDE's menu builder for an extension's dynamic command anchor: when its menu opens it creates one item per
	/// command the anchor has, showing the state the command set (<c>SetEnabledState</c>, <c>SetVisibilityState</c>,
	/// <c>IsChecked</c>), and runs the command through <paramref name="execute"/>. An anchor that creates its items when its
	/// menu opens (<c>DynamicCommandAnchor.CreateMenuItems</c>) shows those instead.
	/// </summary>
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
	public sealed class ExtensionDynamicCommandBuilder : IMenuItemBuilder
#pragma warning restore OD0001
	{
		readonly string anchorType;
		readonly Action<string, object> execute;
		readonly Func<object, IReadOnlyList<DynamicMenuItem>> createItems;
		readonly Action<DynamicMenuCommand, object> executeItem;

		/// <param name="execute">Runs the command with this id; the second argument is the menu's caller.</param>
		/// <param name="createItems">For an anchor that creates its items when its menu opens: creates them for the menu's caller; else null.</param>
		/// <param name="executeItem">Runs a created item; the second argument is the menu's caller.</param>
		public ExtensionDynamicCommandBuilder(string anchorType, Action<string, object> execute,
			Func<object, IReadOnlyList<DynamicMenuItem>> createItems = null, Action<DynamicMenuCommand, object> executeItem = null)
		{
			this.createItems = createItems;
			this.executeItem = executeItem;
			this.anchorType = anchorType ?? throw new ArgumentNullException(nameof(anchorType));
			this.execute = execute ?? throw new ArgumentNullException(nameof(execute));
		}

		public string AnchorType => anchorType;

		public IEnumerable<object> BuildItems(Codon codon, object parameter)
			=> createItems != null ? BuildCreatedItems(createItems(parameter), parameter) : BuildCommands(parameter);

		List<object> BuildCreatedItems(IReadOnlyList<DynamicMenuItem> items, object parameter)
		{
			var result = new List<object>();
			foreach (DynamicMenuItem item in items) {
				switch (item) {
					case DynamicMenuSeparator:
						result.Add(new Separator());
						break;
					case DynamicMenuCommandsAt commands:
						result.AddRange(MenuService.CreateMenuItems(null, commands.Owner ?? parameter, commands.Menu.AddInTreePath).Cast<object>());
						break;
					case DynamicSubmenu submenu:
						result.Add(new MenuItem {
							Header = Label(submenu.DisplayName),
							Icon = CreateIcon(submenu.Icon?.Name),
							ToolTip = ToolTip(submenu.TooltipText),
							ItemsSource = BuildCreatedItems(submenu.Items, parameter),
						});
						break;
					case DynamicMenuCommand command:
						var menuItem = new MenuItem {
							Header = Label(command.DisplayName),
							Icon = CreateIcon(command.Icon?.Name),
							IsEnabled = command.IsEnabled,
							IsChecked = command.IsChecked,
							ToolTip = ToolTip(command.TooltipText),
							InputGestureText = command.ShortcutText ?? string.Empty,
						};
						menuItem.Click += (sender, e) => executeItem(command, parameter);
						result.Add(menuItem);
						break;
				}
			}
			return result;
		}

		static string Label(string displayName) => MenuService.ConvertLabel(StringParser.Parse(displayName));

		static string ToolTip(string text) => string.IsNullOrEmpty(text) ? null : StringParser.Parse(text);

		static Image CreateIcon(string iconName)
		{
			if (string.IsNullOrEmpty(iconName))
				return null;
			try {
				return new Image { Source = PresentationResourceService.GetBitmapSource(iconName), Height = 16 };
			} catch (ResourceNotFoundException) {
				return null;
			}
		}

		IEnumerable<object> BuildCommands(object parameter)
		{
			foreach (DynamicCommandInfo info in ExtensionDynamicCommands.Get(anchorType)) {
				string key = DynamicCommand.DynamicStateKey(anchorType, info.Id);
				if (ExtensionCommandStates.Get(key, CommandState.Visible) == false)
					continue;
				var item = new MenuItem {
					Header = MenuService.ConvertLabel(info.DisplayName),
					IsEnabled = ExtensionCommandStates.Get(key, CommandState.Enabled) != false,
					Tag = info.Id,
				};
				if (!string.IsNullOrEmpty(info.TooltipText))
					item.ToolTip = info.TooltipText;
				if (info.Flags.HasFlag(CommandFlags.CanToggle)) {
					item.IsCheckable = false; // the command sets its checked state; a click must not flip it here
					item.IsChecked = ExtensionCommandStates.Get(key, CommandState.Checked) == true;
				}
				item.Icon = CreateIcon(info.IconName);
				string id = info.Id;
				item.Click += (sender, e) => execute(id, parameter);
				yield return item;
			}
		}
	}
}
