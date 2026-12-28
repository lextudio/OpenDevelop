#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// The section of the Start Page with the next walkthroughs the user has not finished: a card for each opens its steps in the
	/// Walkthroughs pad. The user can hide the section; the list in the pad has all walkthroughs and brings it back.
	/// </summary>
	public sealed class WalkthroughCards : StackPanel
	{
		const string HiddenKey = "OpenDevelop.Walkthroughs.HiddenOnStartPage";

		// One row of cards that fills the width, with as many as fit; under each other where not even two do.
		const double MinimumCardWidth = 250;
		const int CardsInOneColumn = 4;

		readonly UniformGrid cards = new() { Rows = 1 };

		public WalkthroughCards()
		{
			var title = new TextBlock { Text = StringParser.Parse("${res:Walkthrough.Learn}"), FontSize = 11 * 96 / 72.0, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 2) };
			title.SetResourceReference(TextBlock.ForegroundProperty, "SelectionForeground");
			Button hide = HeaderButton("${res:Walkthrough.Hide}", () => IsHidden = true);
			hide.ToolTip = StringParser.Parse("${res:Walkthrough.Hide.ToolTip}");
			Button all = HeaderButton("${res:Walkthrough.All}", () => WalkthroughPad.Show(null));
			var header = new Border { Margin = new Thickness(4, 12, 4, 0), CornerRadius = new CornerRadius(15, 15, 0, 0), Padding = new Thickness(15, 0, 15, 0), Child = new DockPanel { Children = { hide, all, title } } };
			header.SetResourceReference(Border.BackgroundProperty, "Selection");
			var body = new Border { Margin = new Thickness(4, 0, 4, 4), CornerRadius = new CornerRadius(0, 0, 15, 15), Padding = new Thickness(15, 15, 5, 5), Child = cards };
			body.SetResourceReference(Border.BackgroundProperty, "ToolWindowBackground");
			Children.Add(header);
			Children.Add(body);
			body.SizeChanged += (_, e) => {
				if (e.WidthChanged)
					FitCards();
			};
			Loaded += (_, _) => {
				WalkthroughService.Current.Changed -= Update;
				WalkthroughService.Current.Changed += Update;
				HiddenChanged -= Update;
				HiddenChanged += Update;
				Update(null, EventArgs.Empty);
			};
			Unloaded += (_, _) => {
				WalkthroughService.Current.Changed -= Update;
				HiddenChanged -= Update;
			};
		}

		static Button HeaderButton(string text, Action click)
		{
			var label = new TextBlock { Text = StringParser.Parse(text), Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.Hand };
			label.SetResourceReference(TextBlock.ForegroundProperty, "SelectionForeground");
			var button = new Button { Content = label, Template = ContentOnly, Margin = new Thickness(15, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
			AutomationProperties.SetName(button, label.Text);
			button.Click += (_, _) => click();
			DockPanel.SetDock(button, Dock.Right);
			return button;
		}

		static readonly ControlTemplate ContentOnly = new(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };

		/// <summary>The user does not want the section on the Start Page.</summary>
		public static bool IsHidden {
			get => SD.PropertyService.Get(HiddenKey, false);
			set {
				if (value == IsHidden)
					return;
				SD.PropertyService.Set(HiddenKey, value);
				HiddenChanged?.Invoke(null, EventArgs.Empty);
			}
		}

		internal static event EventHandler? HiddenChanged;

		void Update(object? sender, EventArgs e)
		{
			cards.Children.Clear();
			if (!IsHidden) {
				foreach (WalkthroughItem walkthrough in WalkthroughService.Current.Walkthroughs.Where(walkthrough => !walkthrough.IsDone)) {
					FrameworkElement card = CreateCard(walkthrough, () => WalkthroughPad.Show(walkthrough.Id));
					card.Margin = new Thickness(0, 0, 10, 10);
					cards.Children.Add(card);
				}
			}
			Visibility = cards.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
			FitCards();
		}

		/// <summary>Shows as many cards as the width has room for, so that no place stays empty beside or below them.</summary>
		void FitCards()
		{
			var body = (Border)cards.Parent;
			int inARow = Math.Clamp((int)((body.ActualWidth - body.Padding.Left - body.Padding.Right) / MinimumCardWidth), 1, Math.Max(1, cards.Children.Count));
			cards.Rows = inARow > 1 ? 1 : 0;
			cards.Columns = inARow;
			int shown = inARow > 1 ? inARow : CardsInOneColumn;
			for (int i = 0; i < cards.Children.Count; i++)
				cards.Children[i].Visibility = i < shown ? Visibility.Visible : Visibility.Collapsed;
		}

		internal static string ProgressText(WalkthroughItem walkthrough)
			=> StringParser.Format("${res:Walkthrough.Progress}", walkthrough.DoneCount, walkthrough.Steps.Count);

		/// <summary>A button with the title, the description and the progress of a walkthrough.</summary>
		internal static Button CreateCard(WalkthroughItem walkthrough, Action open)
		{
			var title = new TextBlock { Text = walkthrough.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
			title.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");
			var description = new TextBlock { Text = walkthrough.Description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
			description.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");
			var progress = new TextBlock { Text = ProgressText(walkthrough) };
			progress.SetResourceReference(TextBlock.ForegroundProperty, "MutedForeground");
			DockPanel.SetDock(title, Dock.Top);
			DockPanel.SetDock(progress, Dock.Bottom);
			var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10), Child = new DockPanel { Children = { title, progress, description } } };
			frame.SetResourceReference(Border.BorderBrushProperty, "Border");
			frame.SetResourceReference(Border.BackgroundProperty, "WindowBackground");
			var card = new Button { Content = frame, Template = ContentOnly, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch };
			AutomationProperties.SetName(card, walkthrough.Title);
			void Highlight(object sender, RoutedEventArgs e) => frame.SetResourceReference(Border.BorderBrushProperty, card.IsMouseOver || card.IsKeyboardFocused ? "Selection" : "Border");
			card.MouseEnter += Highlight;
			card.MouseLeave += Highlight;
			card.GotKeyboardFocus += Highlight;
			card.LostKeyboardFocus += Highlight;
			card.Click += (_, _) => open();
			return card;
		}
	}
}
