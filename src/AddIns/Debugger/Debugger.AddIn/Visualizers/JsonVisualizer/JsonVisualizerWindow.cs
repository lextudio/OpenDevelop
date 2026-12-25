// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;

namespace Debugger.AddIn.Visualizers.JsonVisualizer
{
	/// <summary>
	/// The JSON visualizer, as in Visual Studio: a string holding JSON shown as a tree of its properties and items, and as
	/// indented, highlighted text.
	/// </summary>
	public sealed class JsonVisualizerWindow : Window
	{
		readonly ICSharpCode.AvalonEdit.TextEditor textEditor;

		public JsonVisualizerWindow(string title, string json)
		{
			Title = title;
			Style = GlobalStyles.WindowStyle;
			WindowStartupLocation = WindowStartupLocation.CenterScreen;
			Width = 640;
			Height = 480;

			using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
			FormattedText = Format(document);
			var tree = new TreeView { Margin = new Thickness(2) };
			var root = CreateItem("JSON", document.RootElement);
			root.IsExpanded = true;
			tree.Items.Add(root);
			TreeLines = Flatten(root, 0).ToList();

			textEditor = new ICSharpCode.AvalonEdit.TextEditor {
				Text = FormattedText, IsReadOnly = true, Margin = new Thickness(2),
				HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			};
			if (ICSharpCode.SharpDevelop.SD.EditorControlService.ApplySyntaxHighlighting(textEditor, ".json"))
				HighlightingName = "json";

			var tabs = new TabControl { Margin = new Thickness(2) };
			tabs.Items.Add(new TabItem { Header = StringParser.Parse("${res:Debugger.Visualizer.Tree}"), Content = tree });
			tabs.Items.Add(new TabItem { Header = StringParser.Parse("${res:Debugger.Visualizer.FormattedText}"), Content = textEditor });

			var copy = new Button { Content = StringParser.Parse("${res:Debugger.Visualizer.CopyToClipboard}"), Margin = new Thickness(4), Style = GlobalStyles.ButtonStyle };
			copy.Click += (_, _) => SD.Clipboard.SetText(FormattedText);
			var close = new Button { Content = StringParser.Parse("${res:Global.Close}"), Margin = new Thickness(0, 4, 4, 4), Style = GlobalStyles.ButtonStyle, IsCancel = true };
			close.Click += (_, _) => Close();
			var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { copy, close } };
			DockPanel.SetDock(buttons, Dock.Top);
			Content = new DockPanel { Margin = new Thickness(2), Children = { buttons, tabs } };
		}

		/// <summary>The JSON, indented.</summary>
		public string FormattedText { get; }

		/// <summary>The tree's items, depth first, indented two spaces a level (for tests).</summary>
		public IReadOnlyList<string> TreeLines { get; }

		/// <summary>The language the text is highlighted as, or null.</summary>
		public string HighlightingName { get; }

		/// <summary>Whether <paramref name="text"/> is a JSON object or array.</summary>
		public static bool IsJson(string text)
		{
			string trimmed = text?.Trim();
			if (string.IsNullOrEmpty(trimmed) || !(trimmed[0] == '{' && trimmed[^1] == '}' || trimmed[0] == '[' && trimmed[^1] == ']'))
				return false;
			try {
				using var document = JsonDocument.Parse(trimmed, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
				return true;
			} catch (JsonException) {
				return false;
			}
		}

		internal static string Format(JsonDocument document)
		{
			using var stream = new System.IO.MemoryStream();
			using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
				document.WriteTo(writer);
			return System.Text.Encoding.UTF8.GetString(stream.ToArray());
		}

		static TreeViewItem CreateItem(string name, JsonElement element)
		{
			var item = new TreeViewItem { Header = name + " : " + Summary(element), Tag = name };
			switch (element.ValueKind) {
				case JsonValueKind.Object:
					foreach (var property in element.EnumerateObject())
						item.Items.Add(CreateItem(property.Name, property.Value));
					break;
				case JsonValueKind.Array:
					int index = 0;
					foreach (var value in element.EnumerateArray())
						item.Items.Add(CreateItem("[" + index++ + "]", value));
					break;
			}
			return item;
		}

		static string Summary(JsonElement element) => element.ValueKind switch {
			JsonValueKind.Object => "{" + element.EnumerateObject().Count() + "}",
			JsonValueKind.Array => "[" + element.GetArrayLength() + "]",
			_ => element.GetRawText(),
		};

		static IEnumerable<string> Flatten(TreeViewItem item, int depth)
		{
			yield return new string(' ', depth * 2) + item.Header;
			foreach (var child in item.Items.OfType<TreeViewItem>())
				foreach (string line in Flatten(child, depth + 1))
					yield return line;
		}
	}
}
