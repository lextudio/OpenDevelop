using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using LeXtudio.Translation;
using Path = System.Windows.Shapes.Path;

namespace ICSharpCode.Translations;

/// <summary>The texts of the diagram in the language of the IDE.</summary>
public sealed record RelatedDiagramTexts
{
	/// <summary>The name of a reason, with the term when there is one.</summary>
	public Func<EntryRelation, string, string> Name { get; init; } = (relation, term) => relation + " " + term;
	/// <summary>Why a card is related: the reason, and the words, the term or the area that both have.</summary>
	public Func<EntryRelation, string, string> Why { get; init; } = (relation, common) => relation + ": " + common;
	/// <summary>The translation of a term, or "".</summary>
	public Func<string, string> Term { get; init; } = _ => "";
	/// <summary>What the colour of a card with another translation means, for the legend.</summary>
	public string Other { get; init; } = "Other translation";
	public string Differs { get; init; } = "";
	/// <summary>What is said while the mouse is on no card.</summary>
	public string Hint { get; init; } = "";
	/// <summary>The button that takes the translation of a card over.</summary>
	public string Use { get; init; } = "";
	public ImageSource? UseIcon { get; init; }
}

/// <summary>
/// Draws how an entry is related to others: the entry at the left, a coloured branch for each reason, and on it the entries with
/// their translations as cards. The card under the mouse shows its connection: the way to it moves, the rest fades, the words that
/// both texts have are marked, and a line below says why. A click goes to its entry, which then stands at the left.
/// </summary>
public sealed class RelatedDiagram : DockPanel
{
	const double EntryWidth = 210, BranchWidth = 160, CardWidth = 176, CardHeight = 42, RowHeight = 52, Gap = 34, CardGap = 14, Edge = 8;

	readonly Canvas canvas = new() { VerticalAlignment = VerticalAlignment.Top };
	readonly TextBlock why = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 4, 8, 0) };
	readonly RelatedDiagramTexts texts;
	TextBlock? ownSource;

	public RelatedDiagram(RelatedDiagramTexts texts)
	{
		this.texts = texts;
		var legend = new WrapPanel { Margin = new Thickness(8, 4, 8, 4) };
		foreach (var relation in Enum.GetValues<EntryRelation>()) legend.Children.Add(Meaning(ColorOf(relation), texts.Name(relation, "")));
		legend.Children.Add(Meaning(Amber, "\u2260 " + texts.Other));
		SetDock(legend, Dock.Bottom);
		SetDock(why, Dock.Bottom);
		Children.Add(legend);
		Children.Add(why);
		Children.Add(new ScrollViewer { Content = canvas, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
		canvas.SizeChanged += (_, e) => { if (e.WidthChanged) Draw(); };
	}

	/// <summary>The cards, for tests.</summary>
	internal IEnumerable<Button> Cards => canvas.Children.OfType<Button>().Where(b => b.Tag is RelatedCard);

	/// <summary>The line that says why the card under the mouse is related.</summary>
	internal string Explanation => why.Text;

	static StackPanel Meaning(Color color, string name) => new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 2), Children = {
		new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = Tint(color, 0x60), BorderBrush = Tint(color, 0xFF), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) },
		new TextBlock { Text = name.Trim().TrimEnd(':', '\uFF1A').TrimEnd(), VerticalAlignment = VerticalAlignment.Center } } };

	const double SourceOpacity = 0.8;

	static readonly Color Amber = Color.FromRgb(0xE3, 0xA0, 0x08), Accent = Color.FromRgb(0x33, 0x99, 0xFF);

	internal static readonly ControlTemplate CardTemplate = (ControlTemplate)XamlReader.Parse("""
		<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="{x:Type Button}">
		  <Grid>
		    <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="5" />
		    <Border x:Name="Over" Background="{TemplateBinding BorderBrush}" CornerRadius="5" Opacity="0" />
		    <ContentPresenter Margin="{TemplateBinding Padding}" VerticalAlignment="Center" />
		  </Grid>
		  <ControlTemplate.Triggers>
		    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Over" Property="Opacity" Value="0.35" /></Trigger>
		    <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Over" Property="Opacity" Value="0.35" /></Trigger>
		  </ControlTemplate.Triggers>
		</ControlTemplate>
		""");

	TranslatorRow? entry;
	IReadOnlyList<RelatedBranch> branches = [];

	/// <summary>A card was clicked.</summary>
	public Action<TranslatorRow> Go { get; init; } = _ => { };
	/// <summary>The translation of a card is wanted for the entry.</summary>
	public Action<TranslatorRow>? Use { get; init; }
	/// <summary>The rest of a branch, for which there is no room, was clicked.</summary>
	public Action ShowAll { get; init; } = () => { };

	public static Color ColorOf(EntryRelation relation) => relation switch {
		EntryRelation.SameText => Color.FromRgb(0x2E, 0xA0, 0x43),
		EntryRelation.SimilarText => Color.FromRgb(0x33, 0x99, 0xFF),
		EntryRelation.SameTerm => Color.FromRgb(0xA3, 0x71, 0xF7),
		_ => Color.FromRgb(0x17, 0xA2, 0xA2)
	};

	public void Show(TranslatorRow? entry, IEnumerable<RelatedEntry> related)
	{
		this.entry = entry;
		branches = entry == null ? [] : RelatedBranch.Of(entry, related);
		canvas.Height = Math.Max(1.6, branches.Count) * RowHeight + 2 * Edge;
		Draw();
	}

	void Draw()
	{
		canvas.Children.Clear();
		why.Text = "";
		if (entry == null || canvas.ActualWidth <= 0) return;
		why.Text = branches.Count == 0 ? "" : texts.Hint;
		var middle = canvas.Height / 2;
		const double branchAt = Edge + EntryWidth + Gap, cardsAt = branchAt + BranchWidth + Gap / 2;
		var room = Math.Max(1, (int)((canvas.ActualWidth - cardsAt - 44 + CardGap) / (CardWidth + CardGap)));

		var height = Math.Min(canvas.Height - 4, 78);
		var own = Texts(entry.Source, entry.Translation, 2);
		ownSource = (TextBlock)own.Children[0];
		var ownCard = new Border { Background = Tint(Accent, 0x22), BorderBrush = Tint(Accent, 0xFF), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 4, 8, 4), Child = own, ToolTip = entry.Context };
		Place(ownCard, Edge, middle - height / 2, EntryWidth, height);

		for (var i = 0; i < branches.Count; i++) {
			var branch = branches[i];
			var color = ColorOf(branch.Relation);
			var y = Edge + RowHeight * (i + 0.5);
			var term = branch.Term.Length > 0 && texts.Term(branch.Term) is { Length: > 0 } translated ? branch.Term + " \u2192 " + translated : branch.Term;
			var name = texts.Name(branch.Relation, term);
			var chip = new Border { Background = Tint(color, 0x38), BorderBrush = Tint(color, 0x90), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(11), Padding = new Thickness(8, 2, 8, 3), ToolTip = name,
				Child = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
			// The way to a card: what it consists of, from the entry on.
			var way = new List<FrameworkElement> { ownCard, Line(new Point(Edge + EntryWidth, middle), new Point(branchAt, y), color), chip };
			Place(chip, branchAt, y - 12, BranchWidth, 24);

			var from = branchAt + BranchWidth;
			foreach (var card in branch.Cards.Take(room)) {
				var x = from == branchAt + BranchWidth ? cardsAt : from + CardGap;
				way.Add(Line(new Point(from, y), new Point(x, y), color));
				var button = Card(card, color);
				Place(button, x, y - CardHeight / 2, CardWidth, CardHeight);
				FrameworkElement[] parts = [.. way, button];
				button.MouseEnter += (_, _) => Explain(branch, card, term, parts, color);
				button.MouseLeave += (_, _) => Rest();
				button.GotKeyboardFocus += (_, _) => Explain(branch, card, term, parts, color);
				button.LostKeyboardFocus += (_, _) => Rest();
				from = x + CardWidth;
			}
			if (branch.Cards.Count > room) {
				var more = Button("+" + (branch.Cards.Count - room), color);
				more.Click += (_, _) => ShowAll();
				Place(more, from + 6, y - 12, 38, 24);
			}
		}
	}

	/// <summary>Shows how a card is connected with the entry.</summary>
	void Explain(RelatedBranch branch, RelatedCard card, string term, FrameworkElement[] way, Color color)
	{
		Rest();
		foreach (FrameworkElement element in canvas.Children) {
			if (!way.Contains(element)) Fade(element, 0.25);
			else if (element is Path line) {
				line.StrokeThickness = 3;
				line.StrokeDashArray = [3, 1.5];
				if (SystemParameters.ClientAreaAnimation)
					line.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(4.5, 0, TimeSpan.FromMilliseconds(450)) { RepeatBehavior = RepeatBehavior.Forever });
			}
		}
		var common = branch.Relation switch {
			EntryRelation.SameTerm => RelatedEntries.WordsOf(branch.Term),
			EntryRelation.Nearby => [],
			_ => RelatedEntries.CommonWords(entry!.Source, card.Row.Source)
		};
		if (common.Count > 0) {
			Mark(ownSource!, common, branch.Relation == EntryRelation.SameTerm, color);
			Mark(TextsOf((Button)way[^1]), common, branch.Relation == EntryRelation.SameTerm, color);
		}
		why.Text = texts.Why(branch.Relation, branch.Relation switch {
			EntryRelation.SameTerm => term,
			EntryRelation.Nearby => RelatedEntries.AreaOf(entry!),
			_ => string.Join(", ", common)
		}) + (card.Differs ? " " + texts.Differs : "");
	}

	void Rest()
	{
		foreach (FrameworkElement element in canvas.Children) {
			if (element.Opacity < 1 || element.HasAnimatedProperties) Fade(element, 1);
			if (element is Path { StrokeThickness: > 2 } line) {
				line.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
				line.StrokeDashArray = null;
				line.StrokeThickness = 2;
			}
			if (element is Button { Tag: RelatedCard } button) Unmark(TextsOf(button));
		}
		if (ownSource != null) Unmark(ownSource);
		why.Text = texts.Hint;
	}

	static void Fade(FrameworkElement element, double opacity)
	{
		if (SystemParameters.ClientAreaAnimation) element.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, TimeSpan.FromMilliseconds(150)));
		else element.Opacity = opacity;
	}

	/// <summary>Gives the words that both texts have the colour of the branch. A term is there in its word forms too.</summary>
	static void Mark(TextBlock block, IReadOnlyCollection<string> words, bool forms, Color color)
	{
		var text = (string)block.Tag;
		block.Inlines.Clear();
		var at = 0;
		foreach (var (start, length) in RelatedEntries.WordsAt(text, w => words.Any(c => forms ? w.StartsWith(c, StringComparison.OrdinalIgnoreCase) : w.Equals(c, StringComparison.OrdinalIgnoreCase)))) {
			block.Inlines.Add(new Run(text[at..start]));
			block.Inlines.Add(new Run(text.Substring(start, length)) { Background = Tint(color, 0x70), FontWeight = FontWeights.SemiBold });
			at = start + length;
		}
		block.Inlines.Add(new Run(text[at..]));
		block.Opacity = 1;
	}

	static void Unmark(TextBlock block)
	{
		if (block.Opacity < 1) return;
		block.Text = (string)block.Tag;
		block.Opacity = SourceOpacity;
	}

	static TextBlock TextsOf(Button card) => (TextBlock)((DockPanel)card.Content).Children.OfType<StackPanel>().First().Children[0];

	Button Card(RelatedCard card, Color color)
	{
		var row = card.Row;
		var block = Texts(row.Source, (card.Differs ? "\u2260 " : "") + row.Translation, 1);
		var content = new DockPanel();
		if (Use != null && !entry!.IsReadOnly && row.Translation != entry.Translation) {
			var use = Button(texts.UseIcon == null ? "\u2190" : new Image { Source = texts.UseIcon, Width = 16, Height = 16 }, card.Differs ? Amber : color);
			(use.Padding, use.Margin, use.VerticalAlignment, use.ToolTip) = (new Thickness(2), new Thickness(4, 0, -3, 0), VerticalAlignment.Center, texts.Use);
			AutomationProperties.SetName(use, texts.Use + ": " + row.Translation);
			use.Click += (_, e) => {
				e.Handled = true; // the card itself goes to its entry
				Use(row);
			};
			SetDock(use, Dock.Right);
			content.Children.Add(use);
		}
		if (card.Count > 1) {
			var count = new TextBlock { Text = "\u00D7" + card.Count, Opacity = 0.75, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
			SetDock(count, Dock.Right);
			content.Children.Add(count);
		}
		content.Children.Add(block);
		var button = Button(content, card.Differs ? Amber : color);
		button.Tag = card;
		button.ToolTip = string.Join("\n", new[] { row.Source, row.Translation, row.ReviewText, row.Context }.Where(t => t.Length > 0));
		AutomationProperties.SetName(button, row.Source + ": " + row.Translation);
		button.Click += (_, _) => Go(row);
		return button;
	}

	Button Button(object content, Color color)
	{
		var button = new Button { Content = content, Template = CardTemplate, Background = Tint(color, 0x1C), BorderBrush = Tint(color, 0xA0), BorderThickness = new Thickness(1),
			Padding = new Thickness(7, 2, 7, 2), HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = System.Windows.Input.Cursors.Hand };
		// A button has a text colour of its own, which is not the theme's.
		button.SetBinding(Control.ForegroundProperty, new Binding { Source = this, Path = new PropertyPath(TextElement.ForegroundProperty) });
		return button;
	}

	static StackPanel Texts(string source, string translation, int lines) => new() { VerticalAlignment = VerticalAlignment.Center, Children = {
		Text(source, FontWeights.Normal, SourceOpacity, lines), Text(translation, FontWeights.SemiBold, 1, lines) } };

	static TextBlock Text(string text, FontWeight weight, double opacity, int lines)
	{
		text = text.ReplaceLineEndings(" ");
		return new() { Text = text, Tag = text, FontWeight = weight, Opacity = opacity, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxHeight = lines * 17 };
	}

	Path Line(Point from, Point to, Color color)
	{
		var half = (to.X - from.X) / 2;
		var figure = new PathFigure(from, [new BezierSegment(new Point(from.X + half, from.Y), new Point(to.X - half, to.Y), to, true)], false);
		var line = new Path { Data = new PathGeometry([figure]), Stroke = Tint(color, 0xB0), StrokeThickness = 2, IsHitTestVisible = false };
		canvas.Children.Add(line);
		return line;
	}

	void Place(FrameworkElement element, double x, double y, double width, double height)
	{
		(element.Width, element.Height) = (width, height);
		Canvas.SetLeft(element, x);
		Canvas.SetTop(element, y);
		canvas.Children.Add(element);
	}

	static SolidColorBrush Tint(Color color, byte alpha)
	{
		var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
		brush.Freeze();
		return brush;
	}
}
