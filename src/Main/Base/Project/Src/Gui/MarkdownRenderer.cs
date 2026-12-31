#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Navigation;
using ICSharpCode.SharpDevelop;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MarkdownBlock = Markdig.Syntax.Block;
using MarkdownTable = Markdig.Extensions.Tables.Table;
using MarkdownTableCell = Markdig.Extensions.Tables.TableCell;
using MarkdownTableRow = Markdig.Extensions.Tables.TableRow;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// Renders Markdown (CommonMark with the advanced extensions) as a WPF <see cref="FlowDocument"/>: headings, code blocks
/// in the IDE's code font, tables and links.
/// </summary>

public static class MarkdownRenderer
{
	static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
		.UseAdvancedExtensions()
		.Build();

	static readonly Brush CodeBorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));

	/// <param name="compact">For a tooltip: code blocks without their header and Copy button.</param>
	public static FlowDocument Render(string? markdown, bool compact = false)
	{
		var document = new FlowDocument {
			PagePadding = new Thickness(0),
			FontSize = 13,
		};
		// The style of the system for a document has a serif font.
		document.SetResourceReference(FlowDocument.FontFamilyProperty, SystemFonts.MessageFontFamilyKey);
		if (string.IsNullOrWhiteSpace(markdown))
			return document;

		var parsed = Markdown.Parse(markdown, Pipeline);
		AddBlocks(document.Blocks, parsed, compact);
		return document;
	}

	static void AddBlocks(BlockCollection blocks, ContainerBlock container, bool compact)
	{
		foreach (var block in container)
			AddBlock(blocks, block, compact);
	}

	static void AddBlock(BlockCollection blocks, MarkdownBlock block, bool compact)
	{
		switch (block) {
			case HeadingBlock heading:
				var headingParagraph = new Paragraph {
					FontSize = heading.Level switch {
						1 => 20,
						2 => 17,
						3 => 15,
						_ => 13,
					},
					FontWeight = FontWeights.SemiBold,
					Margin = new Thickness(0, 4, 0, 6),
				};
				AddInlines(headingParagraph.Inlines, heading.Inline);
				blocks.Add(headingParagraph);
				break;
			case ParagraphBlock paragraphBlock:
				var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
				AddInlines(paragraph.Inlines, paragraphBlock.Inline);
				blocks.Add(paragraph);
				break;
			case ListBlock listBlock:
				AddList(blocks, listBlock, compact);
				break;
			case QuoteBlock quote:
				var section = new Section {
					BorderBrush = Brushes.Gray,
					BorderThickness = new Thickness(3, 0, 0, 0),
					Padding = new Thickness(8, 0, 0, 0),
					Margin = new Thickness(0, 2, 0, 6),
				};
				AddBlocks(section.Blocks, quote, compact);
				blocks.Add(section);
				break;
			case FencedCodeBlock fenced:
				AddCodeBlock(blocks, fenced.Lines.ToString(), fenced.Info, compact);
				break;
			case CodeBlock code:
				AddCodeBlock(blocks, code.Lines.ToString(), null, compact);
				break;
			case MarkdownTable table:
				AddTable(blocks, table, compact);
				break;
			case ThematicBreakBlock:
				blocks.Add(new BlockUIContainer(new Border {
					BorderBrush = Brushes.Gray,
					BorderThickness = new Thickness(0, 1, 0, 0),
					Margin = new Thickness(0, 6, 0, 6),
					Height = 1,
				}));
				break;
			case HtmlBlock html:
				AddCodeBlock(blocks, html.Lines.ToString(), null, compact);
				break;
			case LeafBlock leaf when leaf.Lines.Count > 0:
				var fallback = new Paragraph(new Run(leaf.Lines.ToString())) { Margin = new Thickness(0, 0, 0, 6) };
				blocks.Add(fallback);
				break;
		}
	}

	static void AddList(BlockCollection blocks, ListBlock block, bool compact)
	{
		var list = new List {
			MarkerStyle = block.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
			StartIndex = block.IsOrdered && int.TryParse(block.OrderedStart, out var start) ? start : 1,
			Margin = new Thickness(20, 0, 0, 6),
		};
		foreach (var child in block) {
			if (child is not ListItemBlock item)
				continue;
			var listItem = new ListItem();
			AddBlocks(listItem.Blocks, item, compact);
			list.ListItems.Add(listItem);
		}
		ListBullets.WriteWhereFontIsMissing(list);
		blocks.Add(list);
	}

	static void AddCodeBlock(BlockCollection blocks, string text, string? language, bool compact)
	{
		if (compact) {
			blocks.Add(new Paragraph(new Run(text)) { FontFamily = CodeFont, Margin = new Thickness(0, 0, 0, 6) });
			return;
		}
		var textBox = new TextBox {
			Text = text,
			IsReadOnly = true,
			AcceptsReturn = true,
			AcceptsTab = true,
			BorderThickness = new Thickness(0),
			Background = Brushes.Transparent,
			FontFamily = CodeFont,
			FontSize = 12,
			Padding = new Thickness(8),
			TextWrapping = TextWrapping.NoWrap,
			HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
			VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
			MaxHeight = 400,
		};
		var content = new DockPanel { LastChildFill = true };
		var header = new DockPanel { LastChildFill = false, Margin = new Thickness(8, 4, 8, 0) };
		var label = string.IsNullOrWhiteSpace(language) ? "code" : language.Split(' ', '\t')[0];
		header.Children.Add(new TextBlock {
			Text = label,
			FontSize = 11,
			Opacity = 0.6,
			VerticalAlignment = VerticalAlignment.Center,
		});
		var copy = new Button {
			Content = "Copy",
			FontSize = 11,
			Padding = new Thickness(6, 0, 6, 0),
			Margin = new Thickness(8, 0, 0, 0),
			Background = Brushes.Transparent,
			BorderThickness = new Thickness(0),
		};
		copy.Click += (_, _) => {
			try { Clipboard.SetText(text ?? string.Empty); } catch (Exception) { }
		};
		DockPanel.SetDock(copy, Dock.Right);
		header.Children.Add(copy);
		DockPanel.SetDock(header, Dock.Top);
		content.Children.Add(header);
		content.Children.Add(textBox);

		var border = new Border {
			BorderBrush = CodeBorderBrush,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(3),
			Margin = new Thickness(0, 2, 0, 6),
			Child = content,
		};
		blocks.Add(new BlockUIContainer(border));
	}

	static void AddTable(BlockCollection blocks, MarkdownTable markdownTable, bool compact)
	{
		var columnCount = markdownTable
			.OfType<MarkdownTableRow>()
			.Select(row => row.Count)
			.DefaultIfEmpty(0)
			.Max();
		if (columnCount == 0)
			return;

		var table = new Table {
			CellSpacing = 0,
			Margin = new Thickness(0, 2, 0, 8),
		};
		for (var i = 0; i < columnCount; i++)
			table.Columns.Add(new TableColumn());

		var rowGroup = new TableRowGroup();
		table.RowGroups.Add(rowGroup);
		foreach (var markdownRow in markdownTable.OfType<MarkdownTableRow>()) {
			var row = new TableRow();
			foreach (var markdownCell in markdownRow.OfType<MarkdownTableCell>()) {
				var cell = new TableCell {
					BorderBrush = CodeBorderBrush,
					BorderThickness = new Thickness(0.5),
					Padding = new Thickness(6, 3, 6, 3),
					FontWeight = markdownRow.IsHeader ? FontWeights.SemiBold : FontWeights.Normal,
				};
				AddBlocks(cell.Blocks, markdownCell, compact);
				row.Cells.Add(cell);
			}
			rowGroup.Rows.Add(row);
		}
		blocks.Add(table);
	}

	static void AddInlines(InlineCollection target, ContainerInline? container)
	{
		if (container == null)
			return;
		foreach (var inline in container) {
			switch (inline) {
				case LiteralInline literal:
					target.Add(new Run(literal.Content.ToString()));
					break;
				case EmphasisInline emphasis:
					AddEmphasis(target, emphasis);
					break;
				case CodeInline code:
					target.Add(new Run(code.Content) {
						FontFamily = CodeFont,
						Background = CodeBorderBrush,
					});
					break;
				case LinkInline link:
					var hyperlink = new Hyperlink();
					AddInlines(hyperlink.Inlines, link);
					if (Uri.TryCreate(link.Url, UriKind.Absolute, out var uri)) {
						hyperlink.NavigateUri = uri;
						hyperlink.RequestNavigate += OnRequestNavigate;
					}
					target.Add(hyperlink);
					break;
				case AutolinkInline autolink:
					var autoHyperlink = new Hyperlink(new Run(autolink.Url));
					if (Uri.TryCreate(autolink.Url, UriKind.Absolute, out var autoUri)) {
						autoHyperlink.NavigateUri = autoUri;
						autoHyperlink.RequestNavigate += OnRequestNavigate;
					}
					target.Add(autoHyperlink);
					break;
				case LineBreakInline:
					target.Add(new LineBreak());
					break;
				case HtmlInline html:
					target.Add(new Run(html.Tag));
					break;
				case HtmlEntityInline entity:
					target.Add(new Run(entity.Transcoded.ToString()));
					break;
				case Markdig.Extensions.TaskLists.TaskList task:
					target.Add(new Run(task.Checked ? "[x]" : "[ ]"));
					break;
				case Markdig.Extensions.Mathematics.MathInline math:
					// Often no formula but two amounts of money in one line.
					string dollars = new('$', math.DelimiterCount);
					target.Add(new Run(dollars + math.Content + dollars));
					break;
				case ContainerInline other:
					AddInlines(target, other);
					break;
				// Without a text of its own ToString gives the name of the type.
				case var other when other.ToString() is { } text && text != other.GetType().ToString():
					target.Add(new Run(text));
					break;
			}
		}
	}

	static void AddEmphasis(InlineCollection target, EmphasisInline emphasis)
	{
		if (emphasis.DelimiterCount >= 3) {
			var boldItalic = new Bold();
			var italic = new Italic();
			AddInlines(italic.Inlines, emphasis);
			boldItalic.Inlines.Add(italic);
			target.Add(boldItalic);
		} else if (emphasis.DelimiterCount == 2) {
			var bold = new Bold();
			AddInlines(bold.Inlines, emphasis);
			target.Add(bold);
		} else {
			var italic = new Italic();
			AddInlines(italic.Inlines, emphasis);
			target.Add(italic);
		}
	}

	static void OnRequestNavigate(object sender, RequestNavigateEventArgs e)
	{
		try {
			ShellOpener.Current.OpenLink(e.Uri.AbsoluteUri);
		} catch (Exception) {
			// A malformed or unsupported link must not break the transcript.
		}
		e.Handled = true;
	}

	static FontFamily CodeFont {
		get {
			try {
				var fonts = SD.GetService<IFontService>();
				if (fonts != null)
					return fonts.ResolveFamily(fonts.GetDefaultFontFamily(FontRole.CodeEditor));
			} catch (Exception) {
				// The font service is not available in a test or early-startup context.
			}
			return new FontFamily(OperatingSystem.IsMacOS() ? "Menlo" : "Consolas");
		}
	}
}

/// <summary>
/// Converts a Markdown string into a <see cref="FlowDocument"/> (<see cref="MarkdownRenderer"/>). XAML, Remote UI
/// included, uses it as <c>{core:MarkdownConverter}</c>, for example as the <c>Document</c> of a
/// <c>FlowDocumentScrollViewer</c>.
/// </summary>
public sealed class MarkdownConverter : System.Windows.Data.IValueConverter
{
	public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
		=> MarkdownRenderer.Render(value as string);

	public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
		=> throw new NotSupportedException();
}
