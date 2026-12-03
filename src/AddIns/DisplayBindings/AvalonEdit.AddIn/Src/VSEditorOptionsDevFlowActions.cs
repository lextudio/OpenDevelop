// DevFlow actions to verify, in the running IDE, that the indentation settings live in the editor option registry and
// that the IDE's option class (CodeEditorOptions), the registry, the active VS text view and the AvalonEdit control agree
// (IndentationOptionsFacade). A unit test cannot show the part that matters here: stored settings loading through the
// real PropertyService, and the editor control following a change.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;

using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using LeXtudio.DevFlow.Agent.Core;
using LeXtudio.OpenDevelop.VSEditor;
using Microsoft.Maui.DevFlow.Agent.Core;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Editor.OptionsExtensionMethods;

namespace ICSharpCode.AvalonEdit.AddIn
{
	[DevFlowUIThread]
	public static class VSEditorOptionsDevFlowActions
	{
		static IEditorOptions Registry {
			get { return AvalonEditorOptionsFactoryService.Default.GlobalOptions; }
		}

		static object Snapshot(IEditorOptions options)
		{
			return new {
				convertTabsToSpaces = options.GetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId),
				indentSize = options.GetOptionValue(DefaultOptions.IndentSizeOptionId),
				tabSize = options.GetOptionValue(DefaultOptions.TabSizeOptionId),
				indentStyle = options.GetOptionValue(DefaultOptions.IndentStyleId).ToString(),
			};
		}

		static string Report()
		{
			var ide = CodeEditorOptions.Instance;
			var editor = SD.Workbench.ActiveViewContent?.GetService(typeof(ITextEditor)) as ITextEditor;
			var view = editor?.GetService(typeof(ITextView)) as ITextView;
			TextArea textArea = (editor as AvalonEditTextEditorAdapter)?.TextEditor?.TextArea;

			// What would be written to the settings file now, without writing it.
			XElement stored = SD.PropertyService.MainPropertiesContainer.Save()
				.Descendants()
				.FirstOrDefault(e => (string)e.Attribute("key") == "CodeEditorOptions");

			string configDirectory = SD.PropertyService.ConfigDirectory.ToString();
			return JsonSerializer.Serialize(new {
				configDirectory,
				propertiesFileExists = System.IO.File.Exists(System.IO.Path.Combine(configDirectory, "OpenDevelopProperties.xml")),
				ide = new {
					convertTabsToSpaces = ide.ConvertTabsToSpaces,
					indentationSize = ide.IndentationSize,
					useSmartIndentation = ide.UseSmartIndentation,
					indentationString = ide.IndentationString,
					fontSize = ide.FontSize,
					showLineNumbers = ide.ShowLineNumbers,
					highlightBrackets = ide.HighlightBrackets,
					enableQuickClassBrowser = ide.EnableQuickClassBrowser,
				},
				registry = Snapshot(Registry),
				view = view == null ? null : Snapshot(view.Options),
				control = textArea == null ? null : new {
					convertTabsToSpaces = textArea.Options.ConvertTabsToSpaces,
					indentationSize = textArea.Options.IndentationSize,
					sameObjectAsIde = ReferenceEquals(textArea.Options, ide),
				},
				stored = stored?.ToString(),
			}, new JsonSerializerOptions { WriteIndented = true });
		}

		[DevFlowAction("od.vseditor.behavior-options-texts", Description = "Create the editor Behaviour options page (the one with the indentation settings) and list the text of every TextBlock in it, to verify that the page loads at run time and carries its explanation of .editorconfig overrides")]
		public static string BehaviorOptionsTexts()
		{
			var texts = new List<string>();
			void Walk(object node) {
				if (node is TextBlock block && !string.IsNullOrEmpty(block.Text))
					texts.Add(block.Text);
				if (node is DependencyObject element)
					foreach (object child in LogicalTreeHelper.GetChildren(element))
						Walk(child);
			}
			Walk(new BehaviorOptions());
			return JsonSerializer.Serialize(new { success = true, texts });
		}

		[DevFlowAction("od.editor.syntax-theme-options", Description = "Create the Syntax Theme options page, report its two theme lists and selections, optionally pick a light and a dark theme in it and save it (as the options dialog's OK does), and report the stored settings")]
		public static string SyntaxThemeOptionsPage(string light = null, string dark = null)
		{
			var panel = new SyntaxThemeOptions();
			panel.LoadOptions();
			var lightBox = (ComboBox)panel.FindName("lightThemes");
			var darkBox = (ComboBox)panel.FindName("darkThemes");
			var before = new { light = lightBox.SelectedItem as string, dark = darkBox.SelectedItem as string };
			if (!string.IsNullOrEmpty(light))
				lightBox.SelectedItem = light;
			if (!string.IsNullOrEmpty(dark))
				darkBox.SelectedItem = dark;
			bool saved = panel.SaveOptions();
			return JsonSerializer.Serialize(new {
				success = true,
				lightItems = lightBox.Items.Cast<object>().Select(i => i.ToString()).ToArray(),
				darkItems = darkBox.Items.Cast<object>().Select(i => i.ToString()).ToArray(),
				before,
				saved,
				stored = new { light = CodeEditorOptions.Instance.LightSyntaxTheme, dark = CodeEditorOptions.Instance.DarkSyntaxTheme },
			});
		}

		[DevFlowAction("od.vseditor.indentation-options", Description = "Report the indentation settings as the IDE option class, the editor option registry, the active VS text view and the AvalonEdit control each see them, plus what the settings file would contain")]
		public static string IndentationOptions()
		{
			return Report();
		}

		/// <param name="via">"ide" changes CodeEditorOptions, as the Options dialog does; "registry" changes the editor option registry, as an extension would.</param>
		/// <param name="option">convertTabsToSpaces, indentationSize or indentStyle (registry only: none, block or smart); via "ide" also useSmartIndentation.</param>
		[DevFlowAction("od.vseditor.set-indentation-option", Description = "Change one indentation setting from the IDE side (via=ide) or the registry side (via=registry) and report how the IDE option class, the registry, the view and the control follow")]
		public static string SetIndentationOption(string via, string option, string value)
		{
			var ide = CodeEditorOptions.Instance;
			bool boolValue = false;
			int intValue = 0;
			if (option != "indentStyle") {
				if (option == "indentationSize")
					intValue = int.Parse(value);
				else
					boolValue = bool.Parse(value);
			}

			if (via == "ide") {
				switch (option) {
					case "convertTabsToSpaces": ide.ConvertTabsToSpaces = boolValue; break;
					case "indentationSize": ide.IndentationSize = intValue; break;
					case "useSmartIndentation": ide.UseSmartIndentation = boolValue; break;
					default: throw new ArgumentException("unknown option " + option);
				}
			} else if (via == "registry") {
				switch (option) {
					case "convertTabsToSpaces": Registry.SetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId, boolValue); break;
					case "indentationSize":
						Registry.SetOptionValue(DefaultOptions.IndentSizeOptionId, intValue);
						Registry.SetOptionValue(DefaultOptions.TabSizeOptionId, intValue);
						break;
					case "indentStyle":
						Registry.SetOptionValue(DefaultOptions.IndentStyleId, (IndentingStyle)Enum.Parse(typeof(IndentingStyle), value, ignoreCase: true));
						break;
					default: throw new ArgumentException("unknown option " + option);
				}
			} else {
				throw new ArgumentException("via must be ide or registry");
			}

			return Report();
		}
	}
}
