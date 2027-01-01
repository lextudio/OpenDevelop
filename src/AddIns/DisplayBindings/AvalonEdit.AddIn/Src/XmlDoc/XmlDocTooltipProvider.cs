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

// Backend-neutral tooltip provider. Roslyn and LSP both supply QuickInfo through ILanguageService.

using ICSharpCode.Core.Presentation;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.LanguageServices;

namespace ICSharpCode.AvalonEdit.AddIn.XmlDoc
{
	public class XmlDocTooltipProvider : ITextAreaToolTipProvider
	{
		public void HandleToolTipRequest(ToolTipRequestEventArgs e)
		{
			if (!e.InDocument)
				return;
			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null || !registry.TryGetService(e.Editor.FileName, out var service))
				return;
			// The editor shows the answer when it comes and the mouse is still there: the UI thread never waits for a server.
			e.AddAsyncContent(async cancellationToken => {
				var documentId = new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(e.Editor.FileName);
				var quickInfo = await FetchQuickInfoAsync(
					service, documentId, e.Editor.Document.Text, e.Editor.Document.GetOffset(e.LogicalPosition), cancellationToken);
				if (quickInfo == null)
					return null;
				if (quickInfo.IsMarkdown)
					return new FlowDocumentTooltip(MarkdownRenderer.Render(quickInfo.Text, compact: true));
				var builder = new DocumentationUIBuilder();
				if (quickInfo.Sections is { Count: > 0 } sections)
					AddSections(builder, sections);
				else
					builder.AddCodeBlock(quickInfo.Text, keepLargeMargin: true);
				return new FlowDocumentTooltip(builder.CreateFlowDocument());
			});
		}

		/// <summary>
		/// Lays the sections out as Visual Studio does: the signature (<c>Description</c>) in the code font, coloured by its
		/// tags with the editor's semantic colours, then each other section (documentation, returns, exceptions...) as prose.
		/// </summary>
		internal static void AddSections(DocumentationUIBuilder builder, IReadOnlyList<QuickInfoSection> sections)
		{
			foreach (var section in sections) {
				if (section.Parts.Count == 0)
					continue;
				bool code = section.Kind == "Description";
				var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
				if (code)
					paragraph.FontFamily = new FontFamily(FontService.RenderingFamilyName(SD.EditorControlService.GlobalOptions.FontFamily));
				foreach (var part in section.Parts) {
					if (part.Tag == "LineBreak") {
						paragraph.Inlines.Add(new LineBreak());
						continue;
					}
					var run = new Run(part.Text);
					if (code && SemanticType(part.Tag) is { } type && LanguageServiceSemanticColorizer.GetBrush(type) is { } brush)
						run.Foreground = brush;
					paragraph.Inlines.Add(run);
				}
				builder.AddBlock(paragraph);
			}
		}

		/// <summary>
		/// A completion item's description: the signature, which ends at the first line break, in the code font and coloured by its
		/// tags, then the documentation as prose.
		/// </summary>
		internal static FrameworkElement CreateDescription(IReadOnlyList<QuickInfoPart> parts)
		{
			var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
			var codeFont = new FontFamily(FontService.RenderingFamilyName(SD.EditorControlService.GlobalOptions.FontFamily));
			bool code = true;
			foreach (var part in parts) {
				if (part.Tag == "LineBreak") {
					block.Inlines.Add(new LineBreak());
					code = false;
					continue;
				}
				var run = new Run(part.Text);
				if (code)
					run.FontFamily = codeFont;
				if (code && SemanticType(part.Tag) is { } type && LanguageServiceSemanticColorizer.GetBrush(type) is { } brush)
					run.Foreground = brush;
				block.Inlines.Add(run);
			}
			return block;
		}

		/// <summary>The semantic token type whose colour the editor gives a Roslyn text tag, or null for plain text.</summary>
		internal static string SemanticType(string tag) => tag switch {
			"Keyword" => "keyword",
			"Class" or "Record" or "Module" => "class",
			"Struct" or "RecordStruct" => "struct",
			"Interface" => "interface",
			"Enum" => "enum",
			"Delegate" => "type",
			"TypeParameter" => "typeParameter",
			"Method" or "ExtensionMethod" => "method",
			"Property" => "property",
			"Field" or "EnumMember" or "Constant" => "field",
			"Event" => "event",
			"Parameter" => "parameter",
			"Local" or "RangeVariable" => "variable",
			"Namespace" => "namespace",
			"NumericLiteral" => "number",
			"StringLiteral" => "string",
			"Operator" => "operator",
			_ => null,
		};

		static async Task<QuickInfo> FetchQuickInfoAsync(
			ICSharpCode.SharpDevelop.LanguageServices.ILanguageService service,
			ICSharpCode.SharpDevelop.LanguageServices.DocumentId documentId,
			string text,
			int offset,
			CancellationToken cancellationToken)
		{
			await service.UpsertDocumentAsync(documentId, text, cancellationToken).ConfigureAwait(false);
			return await service.GetQuickInfoAsync(documentId, offset, cancellationToken).ConfigureAwait(false);
		}

		sealed class FlowDocumentTooltip : Popup, ITooltip
		{
			FlowDocumentScrollViewer viewer;

			public FlowDocumentTooltip(FlowDocument document)
			{
				TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
				viewer = new FlowDocumentScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
				viewer.Document = document;
				Border border = new DocumentBorder {
					Background = ThemeBrush.Get(SystemColors.InfoBrushKey),
					BorderBrush = ThemeBrush.Get(SystemColors.InfoTextBrushKey),
					BorderThickness = new Thickness(1),
					MaxHeight = 400,
					Child = viewer
				};
				this.Child = border;
				viewer.Foreground = ThemeBrush.Get(SystemColors.InfoTextBrushKey);
				document.FontSize = CodeEditorOptions.Instance.FontSize;
				document.TextAlignment = TextAlignment.Left; // A document is justified otherwise, with wide gaps between the words.
			}

			public bool CloseWhenMouseMovesAway {
				get { return !this.IsKeyboardFocusWithin; }
			}

			/// <summary>
			/// A click into the tooltip, which often covers the next lines, gives it the keyboard. It keeps the keys to copy and to scroll its text;
			/// Escape closes it, and every other key closes it and goes to the editor.
			/// </summary>
			protected override void OnPreviewKeyDown(KeyEventArgs e)
			{
				base.OnPreviewKeyDown(e);
				if (e.Handled || IsOwnKey(e.Key, Keyboard.Modifiers) || MakesText(e.Key, Keyboard.Modifiers) || PlacementTarget is not TextEditor editor)
					return;
				e.Handled = true;
				editor.TextArea.Focus(); // closes the tooltip
				this.IsOpen = false;
				if (e.Key != Key.Escape && PresentationSource.FromVisual(editor) is { } source)
					InputManager.Current.ProcessInput(new KeyEventArgs(e.KeyboardDevice, source, e.Timestamp, e.Key) {
						RoutedEvent = Keyboard.PreviewKeyDownEvent
					});
			}

			static bool IsOwnKey(Key key, ModifierKeys modifiers) => key switch {
				Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin
					or Key.System or Key.ImeProcessed or Key.PageUp or Key.PageDown => true,
				Key.C or Key.A or Key.Insert => modifiers is ModifierKeys.Control or ModifierKeys.Windows,
				Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End => (modifiers & ModifierKeys.Shift) != 0,
				_ => false
			};

			/// <summary>Such a key goes on, because Windows makes no text of a key press that is handled; its text comes to OnPreviewTextInput.</summary>
			static bool MakesText(Key key, ModifierKeys modifiers)
				=> modifiers is ModifierKeys.None or ModifierKeys.Shift or (ModifierKeys.Control | ModifierKeys.Alt)
					&& key is Key.Space or (>= Key.D0 and <= Key.Z) or (>= Key.NumPad0 and <= Key.Divide) or (>= Key.Oem1 and <= Key.Oem102) or Key.DeadCharProcessed;

			protected override void OnPreviewTextInput(TextCompositionEventArgs e)
			{
				base.OnPreviewTextInput(e);
				if (e.Handled || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]) || PlacementTarget is not TextEditor editor)
					return;
				e.Handled = true;
				editor.TextArea.Focus(); // closes the tooltip
				this.IsOpen = false;
				editor.TextArea.PerformTextInput(e.Text);
			}

			protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
			{
				base.OnLostKeyboardFocus(e);
				this.IsOpen = false;
			}

			protected override void OnMouseLeave(MouseEventArgs e)
			{
				base.OnMouseLeave(e);
				// When the mouse is over the popup, it is possible for SharpDevelop to be minimized,
				// or moved into the background, and yet the popup stays open.
				// We don't have a good method here to check whether the mouse moved back into the text area
				// or somewhere else, so we'll just close the popup.
				if (CloseWhenMouseMovesAway)
					this.IsOpen = false;
			}
		}
	}
}
