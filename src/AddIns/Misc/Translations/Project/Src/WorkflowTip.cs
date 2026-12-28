using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ICSharpCode.Core;
using LeXtudio.Translation;
using Path = System.Windows.Shapes.Path;

namespace ICSharpCode.Translations;

/// <summary>How far an entry of a translation project has come.</summary>
public enum WorkflowStep { Untranslated, Check, ToReview, Reviewed }

/// <summary>
/// The tool tip of the state of an entry: the steps from the text without a translation to the reviewed one, with the present one filled,
/// who translated and reviewed it, and what to do next.
/// </summary>
public static partial class WorkflowTip
{
	[GeneratedRegex(@"https://\S+")]
	private static partial Regex Link();

	/// <summary>The step of an entry, or null for one that is not worked on, as an obsolete one.</summary>
	public static WorkflowStep? StepOf(TranslatorRow row) => row.State switch {
		TranslationState.Untranslated => WorkflowStep.Untranslated,
		TranslationState.Fuzzy => WorkflowStep.Check,
		TranslationState.Translated => row.Level == ReviewLevel.Done ? WorkflowStep.Reviewed : WorkflowStep.ToReview,
		_ => null
	};

	/// <summary>What is known about the entry, and as the last line what to do.</summary>
	public static IReadOnlyList<string> Describe(TranslatorRow row)
	{
		if (StepOf(row) is not { } step) return [];
		var lines = new List<string>();
		if (step == WorkflowStep.Check && row.Problems.Any(p => p.Kind == TranslationProblemKind.SourceChanged)) lines.Add(StringParser.Parse("${res:Translator.State.SourceChanged}"));
		var translator = row.Origin.Person.Length > 0 ? row.Origin.Person : row.Origin.Tool;
		if (step != WorkflowStep.Untranslated && translator.Length > 0) lines.Add(StringParser.Format("${res:Translator.State.By}", translator));
		if (step == WorkflowStep.ToReview && row.Level == ReviewLevel.Partly) lines.Add(StringParser.Parse("${res:Translator.Review.Partly}"));
		if (step == WorkflowStep.Reviewed) {
			// Without a reviewer the note says why it counts as reviewed.
			var why = row.Reviewer.Length > 0 ? StringParser.Format("${res:Translator.Review.By}", row.Reviewer) : Link().Replace(row.Notes, "").Trim().TrimEnd(':');
			if (why.Length > 0) lines.Add(why);
		}
		lines.Add(StringParser.Parse("${res:Translator.State.Next." + step + "}"));
		return lines;
	}

	public static string NameOf(WorkflowStep step) => StringParser.Parse(step switch {
		WorkflowStep.Untranslated => "${res:Translator.Untranslated}",
		WorkflowStep.Reviewed => "${res:Translator.Review.Done}",
		_ => "${res:Translator.State." + step + "}"
	});

	/// <summary>The tool tip for an entry, or null when there is nothing to say.</summary>
	public static ToolTip? For(TranslatorRow row) => StepOf(row) is { } step ? new ToolTip { Content = Draw(step, Describe(row), NameOf) } : null;

	/// <summary>Draws the steps with the lines below them.</summary>
	public static FrameworkElement Draw(WorkflowStep step, IReadOnlyList<string> lines, Func<WorkflowStep, string> name)
	{
		var steps = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 6) };
		foreach (var width in new[] { GridLength.Auto, new GridLength(26), GridLength.Auto, new GridLength(26), GridLength.Auto }) steps.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
		steps.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		steps.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

		Place(steps, Chip(WorkflowStep.Untranslated, step, name(WorkflowStep.Untranslated)), 0, 0);
		Place(steps, Arrow("M 4,5 H 20 M 16,1 L 20,5 L 16,9", null), 0, 1);
		Place(steps, Chip(WorkflowStep.ToReview, step, name(WorkflowStep.ToReview)), 0, 2);
		Place(steps, Arrow("M 4,5 H 20 M 16,1 L 20,5 L 16,9", null), 0, 3);
		Place(steps, Chip(WorkflowStep.Reviewed, step, name(WorkflowStep.Reviewed)), 0, 4);
		if (step == WorkflowStep.Check) {
			// The way back, which only an entry in this state has gone.
			var amber = ColorOf(WorkflowStep.Check);
			Place(steps, Chip(WorkflowStep.Check, step, name(WorkflowStep.Check)), 1, 2);
			Place(steps, Arrow("M 26,5 H 4 M 8,1 L 4,5 L 8,9", amber), 1, 3);
			var corner = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() }, RowDefinitions = { new RowDefinition(), new RowDefinition() } };
			corner.Children.Add(new Border { BorderBrush = new SolidColorBrush(amber), BorderThickness = new Thickness(0, 0, 1.5, 1.5), CornerRadius = new CornerRadius(0, 0, 5, 0) });
			Place(steps, corner, 1, 4);
		}

		var panel = new StackPanel { MaxWidth = 420, Children = { steps } };
		for (var i = 0; i < lines.Count; i++)
			panel.Children.Add(new TextBlock { Text = lines[i], TextWrapping = TextWrapping.Wrap, FontWeight = i == lines.Count - 1 ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 0, 0, 2) });
		AutomationProperties.SetName(panel, string.Join(" ", lines.Prepend(name(step) + ".")));
		return panel;
	}

	/// <summary>The colour of a step, as that of its label in the list.</summary>
	public static Color ColorOf(WorkflowStep step) => step switch {
		WorkflowStep.Untranslated => Color.FromRgb(0xE5, 0x53, 0x4B),
		WorkflowStep.Check => Color.FromRgb(0xE3, 0xA0, 0x08),
		WorkflowStep.ToReview => Color.FromRgb(0x33, 0x99, 0xFF),
		_ => Color.FromRgb(0x2E, 0xA0, 0x43)
	};

	static Border Chip(WorkflowStep step, WorkflowStep present, string name)
	{
		var current = step == present;
		var passed = step == WorkflowStep.Untranslated && !current || step == WorkflowStep.ToReview && present == WorkflowStep.Reviewed;
		var color = ColorOf(step);
		return new Border {
			CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(current ? 1.5 : 1), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(0, 2, 0, 2), HorizontalAlignment = HorizontalAlignment.Center,
			Background = current ? new SolidColorBrush(Color.FromArgb(0x50, color.R, color.G, color.B)) : Brushes.Transparent,
			BorderBrush = current ? new SolidColorBrush(color) : new SolidColorBrush(Color.FromArgb(0x80, 0x80, 0x80, 0x80)),
			Child = new TextBlock { Text = (passed ? "\u2713 " : "") + name, FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal, Opacity = current ? 1 : 0.75 }
		};
	}

	static Path Arrow(string data, Color? color) => new() {
		Data = Geometry.Parse(data), Stroke = new SolidColorBrush(color ?? Color.FromRgb(0x80, 0x80, 0x80)), StrokeThickness = 1.5, Width = 26, Height = 10, VerticalAlignment = VerticalAlignment.Center
	};

	static void Place(Grid grid, UIElement element, int row, int column)
	{
		Grid.SetRow(element, row);
		Grid.SetColumn(element, column);
		grid.Children.Add(element);
	}
}
