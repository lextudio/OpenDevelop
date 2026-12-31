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
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>
	/// Creates WPF toolbars from the AddIn Tree.
	/// </summary>
	public static class ToolBarService
	{
		/// <summary>
		/// Style key used for toolbar images.
		/// </summary>
		public static readonly ResourceKey ImageStyleKey = new ComponentResourceKey(typeof(ToolBarService), "ImageStyle");
		
		public static void UpdateStatus(IEnumerable toolBarItems)
		{
			MenuService.UpdateStatus(toolBarItems);
		}
		
		public static IList CreateToolBarItems(UIElement inputBindingOwner, object owner, string addInTreePath)
		{
			return CreateToolBarItems(inputBindingOwner, owner, addInTreePath, AddInTree.BuildItems<ToolbarItemDescriptor>(addInTreePath, owner, false));
		}

		static IList CreateToolBarItems(UIElement inputBindingOwner, object owner, string addInTreePath, IEnumerable<ToolbarItemDescriptor> descriptors, Dictionary<Codon, object> controls = null)
		{
			var arranged = CommandBarCustomization.Arrange(addInTreePath, descriptors, owner, out var removed);
			// A button registers its shortcut when it is created, so those the user removed are created too, for that only.
			foreach (var button in removed.Where(d => (d.Codon.Properties.Contains("type") ? d.Codon.Properties["type"] : "Item") == "Item"))
				CreateToolBarItemFromDescriptor(inputBindingOwner, button);
			// A control names itself, so one that is removed is needed for the list of what can be shown again.
			if (controls != null)
				CreateToolBarItems(inputBindingOwner, removed.Where(d => d.Codon.Properties["type"] == "Custom"), controls);
			return CreateToolBarItems(inputBindingOwner, arranged, controls);
		}
		
		static IList CreateToolBarItems(UIElement inputBindingOwner, IEnumerable descriptors, Dictionary<Codon, object> controls)
		{
			List<object> result = new List<object>();
			foreach (ToolbarItemDescriptor descriptor in descriptors) {
				object item = null;
				if (controls?.TryGetValue(descriptor.Codon, out item) != true) {
					item = CreateToolBarItemFromDescriptor(inputBindingOwner, descriptor);
					if (controls != null && descriptor.Codon.Properties["type"] == "Custom")
						controls.Add(descriptor.Codon, item);
				}
				IMenuItemBuilder submenuBuilder = item as IMenuItemBuilder;
				if (submenuBuilder != null) {
					result.AddRange(submenuBuilder.BuildItems(descriptor.Codon, descriptor.Parameter));
				} else {
					result.Add(item);
				}
			}
			return result;
		}
		
		static object CreateToolBarItemFromDescriptor(UIElement inputBindingOwner, ToolbarItemDescriptor descriptor)
		{
			Codon codon = descriptor.Codon;
			object caller = descriptor.Parameter;
			string type = codon.Properties.Contains("type") ? codon.Properties["type"] : "Item";
			
			switch (type) {
				case "Separator":
					return new ConditionalSeparator(codon, caller, true, descriptor.Conditions);
				case "CheckBox":
					return new ToolBarCheckBox(codon, caller, descriptor.Conditions);
				case "Item":
					return new ToolBarButton(inputBindingOwner, codon, caller, descriptor.Conditions);
				case "DropDownButton":
					return new ToolBarDropDownButton(
						codon, caller, MenuService.CreateUnexpandedMenuItems(
							new MenuService.MenuCreateContext { ActivationMethod = "ToolbarDropDownMenu" },
							descriptor.SubItems), descriptor.Conditions);
				case "SplitButton":
					return new ToolBarSplitButton(
						codon, caller, MenuService.CreateUnexpandedMenuItems(
							new MenuService.MenuCreateContext { ActivationMethod = "ToolbarDropDownMenu" },
							descriptor.SubItems), descriptor.Conditions);
				case "Builder":
					return codon.AddIn.CreateObject(codon.Properties["class"]);
				case "Custom":
					object result = codon.AddIn.CreateObject(codon.Properties["class"]);
					// Note: do NOT pin ToolBar.ComboBoxStyleKey onto ComboBoxes here. That style
					// is Aero2's toolbar-combo chrome with hardcoded light colors which ignores
					// the semantic theme (its arrow is even hardcoded black), so in the dark
					// theme it renders as a broken-looking light patch. The themed implicit
					// ComboBox style from Themes/Theme.Light.xaml & Theme.Dark.xaml gives custom
					// combos the same standard look as the workbench's own combos instead.
					if (result is ICustomToolBarItem)
						((ICustomToolBarItem)result).Initialize(inputBindingOwner, codon, caller);
					return result;
				default:
					throw new System.NotSupportedException("unsupported menu item type : " + type);
			}
		}
		
		static ToolBar CreateToolBar(UIElement inputBindingOwner, object owner, string addInTreePath, AddInTreeNode treeNode)
		{
			var tb = new CoreToolBar();
			ToolBarTray.SetIsLocked(tb, true);
			FillToolBar(tb, inputBindingOwner, owner, addInTreePath, treeNode);
			return tb;
		}

		static void FillToolBar(CoreToolBar tb, UIElement inputBindingOwner, object owner, string addInTreePath, AddInTreeNode treeNode)
		{
			var items = CreateToolBarItems(inputBindingOwner, owner, addInTreePath, treeNode?.BuildChildItems<ToolbarItemDescriptor>(owner) ?? [], tb.Controls);
			tb.ItemsSource = null; // a control that stays must have left its place
			tb.ItemsSource = items;
			UpdateStatus(tb.ItemsSource); // setting Visible is only possible after the items have been added
		}

		static AddInTreeNode FindNode(string addInTreePath) => CommandBarCustomization.IsUserToolBar(addInTreePath) ? null : AddInTree.GetTreeNode(addInTreePath);

		/// <summary>Fills a tool bar made by <see cref="CreateToolBar(UIElement, object, string)"/> or <see cref="CreateToolBars"/> again after the user changed it.</summary>
		public static void RefreshToolBar(ToolBar toolBar, UIElement inputBindingOwner, object owner, string addInTreePath)
			=> FillToolBar((CoreToolBar)toolBar, inputBindingOwner, owner, addInTreePath, FindNode(addInTreePath));
		
		/// <summary>The control of an add-in with this id on a tool bar, also when the user removed it; null for none.</summary>
		public static object FindControl(ToolBar toolBar, string id) => ((CoreToolBar)toolBar).Controls.FirstOrDefault(c => c.Key.Id == id).Value;

		sealed class CoreToolBar : ToolBar, IWeakEventListener
		{
			/// <summary>The controls of the add-ins, kept when the bar is filled again: they follow events of the IDE and have a state.</summary>
			public readonly Dictionary<Codon, object> Controls = [];

			public CoreToolBar()
			{
				// WPF closes the popup of the hidden items only for a button that was put on the bar itself, not for one of its ItemsSource.
				AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) => {
					if (e.OriginalSource is ButtonBase button && Items.Contains(button))
						IsOverflowOpen = false;
				}), true);
				LanguageChangeWeakEventManager.AddListener(this);
				// LibreWPF's implicit-style lookup only queries the exact element type and does
				// not walk BaseType like WPF does (see FrameworkElement.FindImplicitStyleResource),
				// so ToolBar subclasses never pick up the implicit ToolBar style from the
				// semantic theme dictionary (Themes/Theme.Light.xaml / Theme.Dark.xaml). Resolve
				// it by its type key instead and pin it once the strip is realized; the
				// DynamicResource token colors inside the style keep following theme switches,
				// so this is a one-time assignment.
				Loaded += (_, _) => {
					if (Style == null && Application.Current != null)
						Style = Application.Current.TryFindResource(typeof(ToolBar)) as Style;
				};
			}
			
			bool IWeakEventListener.ReceiveWeakEvent(Type managerType, object sender, EventArgs e)
			{
				if (managerType == typeof(LanguageChangeWeakEventManager)) {
					MenuService.UpdateText(this.ItemsSource);
					return true;
				}
				return false;
			}
		}
		
		public static ToolBar CreateToolBar(UIElement inputBindingOwner, object owner, string addInTreePath)
		{
			return CreateToolBar(inputBindingOwner, owner, addInTreePath, FindNode(addInTreePath));
		}
		
		public static ToolBar[] CreateToolBars(UIElement inputBindingOwner, object owner, string addInTreePath)
		{
			AddInTreeNode treeNode;
			try {
				treeNode = AddInTree.GetTreeNode(addInTreePath);
			} catch (TreePathNotFoundException) {
				return Array.Empty<ToolBar>();
			}
			List<ToolBar> toolBars = new List<ToolBar>();
			foreach (KeyValuePair<string, AddInTreeNode> childNode in treeNode.ChildNodes) {
				ToolBar toolbar = CreateToolBar(inputBindingOwner, owner, addInTreePath + "/" + childNode.Key, childNode.Value);
				// Tag the strip with its category id (the child path name, e.g. "Standard",
				// "Build", "ILSpy") so hosts can order strips and build show/hide menus.
				toolbar.Tag = childNode.Key;
				toolBars.Add(toolbar);
			}
			if (addInTreePath == CommandBarCustomization.ToolBarPath) {
				// The strips the user made: all their items are added ones.
				foreach (string id in CommandBarCustomization.Current.UserStrips) {
					ToolBar toolbar = CreateToolBar(inputBindingOwner, owner, addInTreePath + "/" + id, null);
					toolbar.Tag = id;
					toolBars.Add(toolbar);
				}
			}
			return toolBars.ToArray();
		}

		/// <summary>The tool tip of an item without its shortcut; a command the user added or gave a name shows its name. Null for none.</summary>
		internal static string GetToolTip(Codon codon, CommandBarItem look)
		{
			if (look?.Name != null)
				return CommandBarCustomization.StripAccessKey(look.Name);
			if (codon.Properties.Contains("tooltip"))
				return StringParser.Parse(codon.Properties["tooltip"]);
			return codon.Properties.Contains(CommandBarCustomization.DisplayProperty) ? CommandCatalog.StripMnemonic(StringParser.Parse(codon.Properties["label"])) : null;
		}

		internal static object CreateToolBarItemContent(Codon codon, CommandBarItem look)
		{
			object result = null;
			Image image = null;
			Label label = null;
			bool isImage = false;
			bool isLabel = false;
			// Set for a command the user added, which has both.
			string display = look?.Style switch {
				CommandBarItemStyle.TextOnly => "text",
				CommandBarItemStyle.TextOnlyInMenus => codon.Properties.Contains("icon") ? "image" : "text",
				CommandBarItemStyle.ImageAndText => "both",
				_ => codon.Properties[CommandBarCustomization.DisplayProperty]
			};
			if (codon.Properties.Contains("icon") && display != "text")
			{
				image = new Image();
				image.Source = PresentationResourceService.GetBitmapSource(StringParser.Parse(codon.Properties["icon"]));
				// Every icon gets the same 16x16 cell, as in Visual Studio, so every icon button is the same size.
				// The bitmaps are not all square (the step commands are narrow, some are wider than tall): sizing
				// them by aspect ratio made their buttons differ in width. Uniform stretch keeps each icon's
				// proportions inside the cell.
				image.Width = 16;
				image.Height = 16;
				image.Stretch = Stretch.Uniform;
				image.SetResourceReference(FrameworkElement.StyleProperty, ToolBarService.ImageStyleKey);
				isImage = true;
			}
			// A button that shows its picture only can have no label, but a tool tip.
			string text = codon.Properties.Contains("label") ? codon.Properties["label"] : display is "text" or "both" ? codon.Properties["tooltip"] : null;
			if (!string.IsNullOrEmpty(text) && display != "image")
			{
				label = new Label();
				text = StringParser.Parse(text);
				label.Content = look?.Name != null ? CommandBarCustomization.StripAccessKey(look.Name) : string.IsNullOrEmpty(display) ? text : CommandCatalog.StripMnemonic(text);
				label.Padding = new Thickness(0);
				label.VerticalContentAlignment = VerticalAlignment.Center;
				isLabel = true;
			}

			if (isImage && isLabel)
			{
				StackPanel panel = new StackPanel();
				panel.Orientation = Orientation.Horizontal;
				image.Margin = new Thickness(0, 0, 5, 0);
				panel.Children.Add(image);
				panel.Children.Add(label);
				result = panel;
			}
			else
				if (isImage)
			{
				result = image;
			}
			else
				if (isLabel)
			{
				result = label;
			}
			else
			{
				result = codon.Id;
			}

			return result;
		}
	}

	public interface ICustomToolBarItem
	{
		void Initialize(UIElement inputBindingOwner, Codon codon, object owner);
	}
}
