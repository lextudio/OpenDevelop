// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>
	/// Creates WPF menu controls from the AddIn Tree.
	/// </summary>
	public static class MenuService
	{
		internal sealed class MenuCreateContext
		{
			public UIElement InputBindingOwner;
			public string ActivationMethod;
			public bool ImmediatelyExpandMenuBuildersForShortcuts;
		}
		
		static Dictionary<string, System.Windows.Input.ICommand> knownCommands = LoadDefaultKnownCommands();
		
		static Dictionary<string, System.Windows.Input.ICommand> LoadDefaultKnownCommands()
		{
			var knownCommands = new Dictionary<string, System.Windows.Input.ICommand>();
			foreach (Type t in new Type[] { typeof(ApplicationCommands), typeof(NavigationCommands) }) {
				foreach (PropertyInfo p in t.GetProperties()) {
					knownCommands.Add(p.Name, (System.Windows.Input.ICommand)p.GetValue(null, null));
				}
			}
			return knownCommands;
		}
		
		/// <summary>
		/// Gets a known WPF command.
		/// </summary>
		/// <param name="commandName">The name of the command, e.g. "Copy".</param>
		/// <returns>The WPF ICommand with the given name, or null if the command was not found.</returns>
		public static System.Windows.Input.ICommand GetKnownCommand(string commandName)
		{
			if (commandName == null)
				throw new ArgumentNullException("commandName");
			System.Windows.Input.ICommand command;
			lock (knownCommands) {
				if (knownCommands.TryGetValue(commandName, out command))
					return command;
			}
			return null;
		}
		
		/// <summary>
		/// Registers a WPF command for use with the &lt;MenuItem command="name"&gt; syntax.
		/// </summary>
		public static void RegisterKnownCommand(string name, System.Windows.Input.ICommand command)
		{
			if (name == null)
				throw new ArgumentNullException("name");
			if (command == null)
				throw new ArgumentNullException("command");
			lock (knownCommands) {
				knownCommands.Add(name, command);
			}
		}
		
		public static void UpdateStatus(IEnumerable menuItems)
		{
			if (menuItems == null)
				return;
			foreach (object o in menuItems) {
				IStatusUpdate cmi = o as IStatusUpdate;
				if (cmi != null)
					cmi.UpdateStatus();
			}
		}

		/// <summary>
		/// Hides the separators that separate nothing because the entries beside them are hidden: the first and the last of the
		/// menu, and all but one of several in a row.
		/// </summary>
		static void HideExtraSeparators(IEnumerable menuItems)
		{
			bool afterEntry = false;
			ConditionalSeparator last = null;
			foreach (UIElement item in menuItems.OfType<UIElement>().Where(item => item.Visibility == Visibility.Visible)) {
				if (item is not Separator) {
					afterEntry = true;
					last = null;
					continue;
				}
				if (!afterEntry && item is ConditionalSeparator extra) {
					extra.Visibility = Visibility.Collapsed;
					continue;
				}
				if (last != null && !afterEntry)
					last.Visibility = Visibility.Collapsed;
				last = item as ConditionalSeparator;
				afterEntry = false;
			}
			if (last != null)
				last.Visibility = Visibility.Collapsed;
		}
		
		public static void UpdateText(IEnumerable menuItems)
		{
			if (menuItems == null)
				return;
			foreach (object o in menuItems) {
				IStatusUpdate cmi = o as IStatusUpdate;
				if (cmi != null)
					cmi.UpdateText();
			}
		}
		
		public static ContextMenu CreateContextMenu(object owner, string addInTreePath)
		{
			return CreateContextMenu(
				new MenuCreateContext { ActivationMethod = "ContextMenu" },
				owner,
				addInTreePath);
		}

		public static ContextMenu CreateContextMenu(UIElement inputBindingOwner, object owner, string addInTreePath)
		{
			return CreateContextMenu(
				new MenuCreateContext {
					InputBindingOwner = inputBindingOwner,
					ActivationMethod = "ContextMenu"
				},
				owner,
				addInTreePath);
		}

		static ContextMenu CreateContextMenu(MenuCreateContext context, object owner, string addInTreePath)
		{
			int version = CommandBarCustomization.Version;
			IList items = CreateItems();
			return CreateContextMenu(() => {
				// The user can have changed the menu since.
				if (version != CommandBarCustomization.Version) {
					version = CommandBarCustomization.Version;
					items = CreateItems();
				}
				return items;
			});

			IList CreateItems()
			{
				var descriptors = CommandBarCustomization.Arrange(addInTreePath, AddInTree.BuildItems<MenuItemDescriptor>(addInTreePath, owner, false), owner, out var removed);
				// For their shortcuts, as in CreateMenuItems.
				if (context.InputBindingOwner != null)
					CreateUnexpandedMenuItems(context, removed);
				return CreateUnexpandedMenuItems(context, descriptors);
			}
		}
	
		public static ContextMenu ShowContextMenu(UIElement parent, object owner, string addInTreePath)
		{
			ContextMenu menu = new ContextMenu();
			menu.ItemsSource = CreateMenuItems(menu, owner, addInTreePath, "ContextMenu");
			menu.PlacementTarget = parent;
			menu.IsOpen = true;
			return menu;
		}
		
		/// <summary>The same, below a place in the target, as for a menu that the keyboard opens.</summary>
		public static ContextMenu ShowContextMenuBelow(UIElement target, Rect place, object owner, string addInTreePath)
		{
			var menu = new ContextMenu();
			menu.ItemsSource = CreateMenuItems(menu, owner, addInTreePath, "ContextMenu");
			menu.PlacementTarget = target;
			menu.PlacementRectangle = place;
			menu.Placement = PlacementMode.Bottom;
			menu.IsOpen = true;
			return menu;
		}

		/// <summary>
		/// The same for a ContextMenuOpening event, which comes for a right click and also for Shift+F10 and the menu key.
		/// Those have no place, so the menu opens below the row that has the keyboard focus.
		/// </summary>
		public static ContextMenu ShowContextMenu(FrameworkElement parent, object owner, string addInTreePath, ContextMenuEventArgs e)
		{
			var menu = new ContextMenu();
			menu.ItemsSource = CreateMenuItems(menu, owner, addInTreePath, "ContextMenu");
			menu.PlacementTarget = parent;
			if (IsFromKeyboard(e))
				PlaceBelow(menu, e.OriginalSource as FrameworkElement ?? parent, parent);
			menu.IsOpen = true;
			e.Handled = true;
			return menu;
		}

		/// <summary>True for Shift+F10 and the menu key: the event has no position then.</summary>
		public static bool IsFromKeyboard(ContextMenuEventArgs e) => e.CursorLeft == -1 && e.CursorTop == -1;

		static void PlaceBelow(ContextMenu menu, FrameworkElement focused, FrameworkElement parent)
		{
			menu.PlacementTarget = focused;
			// The list itself may have the focus, and its lower edge is far from its rows.
			menu.Placement = focused == parent ? PlacementMode.Relative : PlacementMode.Bottom;
		}

		internal static ContextMenu CreateContextMenu(IList subItems) => CreateContextMenu(() => subItems);

		static ContextMenu CreateContextMenu(Func<IList> getItems)
		{
			var contextMenu = new ContextMenu() {
				ItemsSource = new object[1]
			};
			contextMenu.Opened += (sender, args) => {
				contextMenu.ItemsSource = ExpandMenuBuilders(getItems(), true);
				args.Handled = true;
			};
			return contextMenu;
		}
		
		public static IList CreateMenuItems(UIElement inputBindingOwner, object owner, string addInTreePath, string activationMethod = null, bool immediatelyExpandMenuBuildersForShortcuts = false)
		{
			var descriptors = CommandBarCustomization.Arrange(addInTreePath, AddInTree.BuildItems<MenuItemDescriptor>(addInTreePath, owner, false), owner, out var removed);
			var context = new MenuCreateContext {
				InputBindingOwner = inputBindingOwner,
				ActivationMethod = activationMethod,
				ImmediatelyExpandMenuBuildersForShortcuts = immediatelyExpandMenuBuildersForShortcuts
			};
			IList items = CreateUnexpandedMenuItems(context, descriptors);
			// An item registers its shortcut when it is created, so those the user removed are created too, for that only.
			if (immediatelyExpandMenuBuildersForShortcuts && removed.Count > 0)
				ExpandMenuBuilders(CreateUnexpandedMenuItems(context, removed), false);
			return ExpandMenuBuilders(items, false);
		}
		
		/// <summary>
		/// Binds on <paramref name="inputBindingOwner"/> the shortcuts of a context menu's commands that nothing else there has: the menu itself
		/// exists only while it is open. No menu item is created. Called again after the user customized the menu, it adds what is new.
		/// </summary>
		/// <param name="isInScope">Asked at every key press, before the conditions of the command.</param>
		internal static void RegisterContextMenuShortcuts(UIElement inputBindingOwner, string addInTreePath, Func<bool> isInScope)
		{
			var descriptors = CommandBarCustomization.Arrange(addInTreePath, AddInTree.BuildItems<MenuItemDescriptor>(addInTreePath, null, false), null, out var removed);
			// A removed item keeps its shortcut, as in CreateMenuItems.
			Register(descriptors.Concat(removed));

			void Register(IEnumerable<MenuItemDescriptor> items)
			{
				foreach (var item in items) {
					Codon codon = item.Codon;
					string type = codon.Properties["type"];
					if (type == "Menu" && item.SubItems != null)
						Register(item.SubItems.OfType<MenuItemDescriptor>());
					if (type is "Menu" or "Separator" or "Builder")
						continue;
					string key = CommandKey.FromCodon(codon);
					if (KeyBindingService.Default.IsRegistered(inputBindingOwner, key))
						continue;
					string feature = codon.Properties["command"];
					KeyBindingService.Default.Register(inputBindingOwner, key, codon, codon.Properties["shortcut"],
						new ScopedCommandWrapper(CommandWrapper.CreateLazyCommand(codon, item.Conditions), isInScope),
						string.IsNullOrEmpty(feature) ? codon.Properties["class"] : feature, null);
				}
			}
		}

		// Children of a "Menu" codon are built when the submenu first opens, which is what keeps start-up
		// cheap. A consumer that needs the whole tree without opening it (the macOS native menu bar) asks
		// for it with ExpandSubmenus; the entries stay so later opens still rebuild as before.
		static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MenuItem, IList> pendingSubItems
			= new System.Runtime.CompilerServices.ConditionalWeakTable<MenuItem, IList>();

		/// <summary>
		/// Builds every pending submenu of <paramref name="menu"/> and of its descendants, recursively. The
		/// children are still rebuilt on the next SubmenuOpened, exactly as before.
		/// </summary>
		public static void ExpandSubmenus(ItemsControl menu)
		{
			if (menu == null)
				throw new ArgumentNullException("menu");
			// A MenuItem passed as the root has pending children of its own; the loop below only walks
			// what is already in its Items.
			if (menu is MenuItem root && pendingSubItems.TryGetValue(root, out IList rootSubItems))
				ReplaceMenuItems(root, ExpandMenuBuilders(rootSubItems, true));
			foreach (object entry in menu.Items) {
				if (!(entry is MenuItem item))
					continue;
				if (pendingSubItems.TryGetValue(item, out IList subItems)) {
					ReplaceMenuItems(item, ExpandMenuBuilders(subItems, true));
				}
				ExpandSubmenus(item);
			}
		}

		sealed class MenuItemBuilderPlaceholder
		{
			readonly IMenuItemBuilder builder;
			readonly Codon codon;
			readonly object caller;
			
			public MenuItemBuilderPlaceholder(IMenuItemBuilder builder, Codon codon, object caller)
			{
				this.builder = builder;
				this.codon = codon;
				this.caller = caller;
			}
			
			public IEnumerable<object> BuildItems()
			{
				return builder.BuildItems(codon, caller);
			}
		}
		
		internal static IList CreateUnexpandedMenuItems(MenuCreateContext context, IEnumerable descriptors)
		{
			ArrayList result = new ArrayList();
			if (descriptors != null) {
				foreach (MenuItemDescriptor descriptor in descriptors) {
					result.Add(CreateMenuItemFromDescriptor(context, descriptor));
				}
			}
			return result;
		}
		
		/// <summary>
		/// Creates the menu item builder for a Builder codon's class that is not an <see cref="IMenuItemBuilder"/> itself (an
		/// extension's dynamic command anchor), or returns null to create the class as usual.
		/// </summary>
		public static Func<Type, IMenuItemBuilder> AddInTypeBuilderCreator { get; set; }

		/// <summary>Replaces the builders among <paramref name="items"/> (as <see cref="CreateMenuItems"/> returns them) with their items, as opening the menu does.</summary>
		public static IList ExpandBuilders(IList items) => ExpandMenuBuilders(items, false);

		static IList ExpandMenuBuilders(ICollection input, bool addDummyEntryIfMenuEmpty)
		{
			List<object> result = new List<object>(input.Count);
			foreach (object o in input) {
				MenuItemBuilderPlaceholder p = o as MenuItemBuilderPlaceholder;
				if (p != null) {
					IEnumerable<object> c = p.BuildItems();
					if (c != null)
						result.AddRange(c);
				} else {
					result.Add(o);
					IStatusUpdate statusUpdate = o as IStatusUpdate;
					if (statusUpdate != null) {
						statusUpdate.UpdateStatus();
						statusUpdate.UpdateText();
					}
				}
			}
			HideExtraSeparators(result);
			if (addDummyEntryIfMenuEmpty && result.Count == 0) {
				result.Add(new MenuItem { Header = "(empty menu)", IsEnabled = false });
			}
			return result;
		}

		static void ReplaceMenuItems(MenuItem menuItem, IList items)
		{
			menuItem.ItemsSource = null;
			menuItem.Items.Clear();
			foreach (object item in items) {
				menuItem.Items.Add(item);
			}
		}
		
		static object CreateMenuItemFromDescriptor(MenuCreateContext context, MenuItemDescriptor descriptor)
		{
			Codon codon = descriptor.Codon;
			string type = codon.Properties.Contains("type") ? codon.Properties["type"] : "Command";
			
			switch (type) {
				case "Separator":
					return new ConditionalSeparator(codon, descriptor.Parameter, false, descriptor.Conditions);
				case "CheckBox":
					return new MenuCheckBox(context.InputBindingOwner, codon, descriptor.Parameter, descriptor.Conditions);
				case "Item":
				case "Command":
					return new MenuCommand(context.InputBindingOwner, codon, descriptor.Parameter, context.ActivationMethod, descriptor.Conditions);
				case "Menu":
					var item = new CoreMenuItem(codon, descriptor.Parameter, descriptor.Conditions) {
						SetEnabled = true
					};
					item.Items.Add(new MenuItem());
					var subItems = CreateUnexpandedMenuItems(context, descriptor.SubItems);
					pendingSubItems.Add(item, subItems);
					item.SubmenuOpened += (sender, args) => {
						// SubmenuOpened bubbles, so this handler also runs for every
						// descendant that opens. Only the item's own opening may replace
						// its children: rebuilding an ancestor here would remove the
						// item whose popup is opening, and its SubmenuHeader ->
						// SubmenuItem -> SubmenuHeader role change swaps the template,
						// destroying the already open popup under the pointer. Menu
						// mode then ends and the whole open chain closes (for example
						// Help > Web > SharpDevelop never showed a third level).
						if (!ReferenceEquals(args.OriginalSource, item))
							return;
						ReplaceMenuItems(item, ExpandMenuBuilders(subItems, true));
					};
					if (context.ImmediatelyExpandMenuBuildersForShortcuts)
						ExpandMenuBuilders(subItems, false);
					return item;
				case "Builder":
					// An extension's dynamic command anchor names a type the IDE builds the items for.
					Type builderType = AddInTypeBuilderCreator != null ? codon.AddIn.FindType(codon.Properties["class"]) : null;
					IMenuItemBuilder builder = (builderType != null ? AddInTypeBuilderCreator(builderType) : null)
						?? codon.AddIn.CreateObject(codon.Properties["class"]) as IMenuItemBuilder;
					if (builder == null)
						throw new NotSupportedException("Menu item builder " + codon.Properties["class"] + " does not implement IMenuItemBuilder");
					return new MenuItemBuilderPlaceholder(builder, descriptor.Codon, descriptor.Parameter);
				default:
					throw new NotSupportedException("unsupported menu item type : " + type);
			}
		}
		
		/// <summary>
		/// The id an item made by <see cref="CreateMenuItems"/> has in the AddInTree, the same in every language; null for any other item.
		/// </summary>
		public static string GetMenuItemId(object item) => (item as CoreMenuItem)?.CodonId;

		/// <summary>
		/// Converts from the Windows-Forms style label format (accessor key marked with '&amp;')
		/// to a WPF label format (accessor key marked with '_').
		/// </summary>
		public static string ConvertLabel(string label)
		{
			// "&" marks the access key and "&&" is a literal "&", as in Windows Forms.
			return label.Replace("_", "__").Replace("&&", "\0").Replace("&", "_").Replace("\0", "&");
		}
		
		/// <summary>
		/// Creates an KeyGesture for a shortcut.
		/// </summary>
		public static KeyGesture ParseShortcut(string text)
		{
			return (KeyGesture)new KeyGestureConverter().ConvertFromInvariantString(text.Replace('|', '+'));
		}
		
		public static string GetDisplayStringForShortcut(KeyGesture kg)
		{
			// Note: the original implementation used Win32 P/Invoke (user32.dll ToUnicodeEx etc.)
			// via a WinForms.Keys bridge to render localized key-cap glyphs. That is WinForms/Win32
			// interop with no cross-platform meaning, so it has been stripped; we fall back to the
			// standard WPF-provided display string for the culture.
			string text = kg.GetDisplayStringForCulture(Thread.CurrentThread.CurrentUICulture);
			// That calls the punctuation keys "Oem3" and the like: show what is on the key.
			int key = text.LastIndexOf('+') + 1;
			return text.AsSpan(key).StartsWith("Oem") && GetPunctuation(kg.Key) is { } punctuation ? text.Substring(0, key) + punctuation : text;
		}

		static char? GetPunctuation(Key key)
		{
			// Only Windows tells what its keyboard layout has there; else that of a US keyboard.
			if (OperatingSystem.IsWindows() && (char)(MapVirtualKey((uint)KeyInterop.VirtualKeyFromKey(key), MAPVK_VK_TO_CHAR) & 0x7FFF) is > ' ' and var character)
				return character;
			return key switch {
				Key.OemSemicolon => ';', Key.OemPlus => '=', Key.OemComma => ',', Key.OemMinus => '-', Key.OemPeriod => '.', Key.OemQuestion => '/',
				Key.OemTilde => '`', Key.OemOpenBrackets => '[', Key.OemPipe or Key.OemBackslash => '\\', Key.OemCloseBrackets => ']', Key.OemQuotes => '\'',
				_ => null,
			};
		}

		const uint MAPVK_VK_TO_CHAR = 2;

		[DllImport("user32.dll", EntryPoint = "MapVirtualKeyW", ExactSpelling = true)]
		static extern uint MapVirtualKey(uint code, uint mapType);
	}
}
