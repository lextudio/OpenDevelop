#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// At the right end of the menu row: a menu of the languages of the user interface, the same choice as on the option page. It says
	/// what it is with an icon, for somebody who cannot read the present language.
	/// </summary>
	internal sealed class LanguageButton : Button
	{
		public LanguageButton()
		{
			// A toolbar gives its button style to Button itself only, and this one is in no toolbar.
			SetResourceReference(StyleProperty, ToolBar.ButtonStyleKey);
			Padding = new Thickness(4, 0, 4, 0); // The menu row keeps its height.
			VerticalAlignment = VerticalAlignment.Center;
			Content = new Image { Source = PresentationResourceService.GetBitmapSource("KnownMonikers.Translate"), Width = 16, Height = 16 };
			AutomationProperties.SetAutomationId(this, "UILanguage");
			SD.ResourceService.LanguageChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(UpdateText);
			UpdateText();
		}

		void UpdateText()
		{
			string text = StringParser.Parse("${res:Dialog.Options.IDEOptions.SelectCulture.PanelName}");
			ToolTip = text;
			AutomationProperties.SetName(this, text);
		}

		protected override void OnClick()
		{
			base.OnClick();
			var menu = CreateMenu(UILanguageService.Languages, SelectCulturePanel.CurrentLanguage, language => SelectCulturePanel.CurrentLanguage = language);
			menu.PlacementTarget = this;
			menu.Placement = PlacementMode.Bottom;
			menu.IsOpen = true;
		}

		/// <summary>Every language by its own name, with a check mark at the current one.</summary>
		internal static ContextMenu CreateMenu(IEnumerable<UILanguage> languages, UILanguage current, Action<UILanguage> choose)
		{
			var menu = new ContextMenu();
			foreach (var language in languages) {
				var item = new MenuItem { Header = language.Name, IsChecked = language == current };
				item.Click += (_, _) => {
					if (language != current)
						choose(language);
				};
				menu.Items.Add(item);
			}
			return menu;
		}
	}
}
