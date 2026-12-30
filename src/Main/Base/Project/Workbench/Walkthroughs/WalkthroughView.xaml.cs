#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// The Walkthroughs pad: a list of the walkthroughs of all add-ins, and the steps of the one the user chose. It is a pad and not
	/// a document so that it stays beside the designer or the editor in which the user does the steps.
	/// </summary>
	public partial class WalkthroughView : UserControl
	{
		readonly WalkthroughService service;
		// A build that ends or a program that stops comes without the input that makes the service look again.
		readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
		WalkthroughItem? shown;
		IReadOnlyList<WalkthroughStepRow> rows = [];
		// The step the user works on.
		WalkthroughStepRow? current;

		public WalkthroughView(WalkthroughService service)
		{
			this.service = service ?? throw new ArgumentNullException(nameof(service));
			InitializeComponent();
			timer.Tick += (_, _) => service.Refresh();
			Loaded += (_, _) => {
				service.Changed -= OnChanged;
				service.Changed += OnChanged;
				WalkthroughCards.HiddenChanged -= OnChanged;
				WalkthroughCards.HiddenChanged += OnChanged;
				SD.ResourceService.LanguageChanged -= OnLanguageChanged;
				SD.ResourceService.LanguageChanged += OnLanguageChanged;
				timer.Start();
				Relocalize(); // the language can have changed while another pad was in front
			};
			Unloaded += (_, _) => {
				service.Changed -= OnChanged;
				WalkthroughCards.HiddenChanged -= OnChanged;
				SD.ResourceService.LanguageChanged -= OnLanguageChanged;
				timer.Stop();
			};
			ShowList();
		}

		/// <summary>The id of the walkthrough whose steps are shown; null while the list is shown.</summary>
		public string? ShownId => shown?.Id;

		public void ShowList()
		{
			service.Open = shown = null;
			listPage.Visibility = Visibility.Visible;
			stepsPage.Visibility = Visibility.Collapsed;
			showOnStartPage.IsChecked = !WalkthroughCards.IsHidden;
			cards.Children.Clear();
			foreach (WalkthroughItemGroup group in service.Groups) {
				var items = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
				foreach (WalkthroughItem walkthrough in group.Walkthroughs)
					items.Children.Add(WalkthroughCards.CreateCard(walkthrough, () => Show(walkthrough)));
				cards.Children.Add(CreateHeader(group, items));
				cards.Children.Add(items);
			}
		}

		ToggleButton CreateHeader(WalkthroughItemGroup group, UIElement items)
		{
			var progress = new TextBlock { Text = group.DoneCount + "/" + group.Walkthroughs.Count, Margin = new Thickness(8, 0, 0, 0) };
			progress.SetResourceReference(TextBlock.ForegroundProperty, "MutedForeground");
			DockPanel.SetDock(progress, Dock.Right);
			var title = new TextBlock { Text = group.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
			var header = new ToggleButton { Style = (Style)FindResource("GroupHeader"), Content = new DockPanel { Children = { progress, title } }, IsChecked = !group.IsCollapsed };
			AutomationProperties.SetName(header, group.Title + " " + progress.Text);
			void Update() => items.Visibility = header.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
			Update();
			// Not Click, which a screen reader does not raise.
			header.Checked += (_, _) => Toggled();
			header.Unchecked += (_, _) => Toggled();
			void Toggled()
			{
				group.IsCollapsed = header.IsChecked != true;
				Update();
			}
			return header;
		}

		public void Show(WalkthroughItem walkthrough)
		{
			service.Open = shown = walkthrough;
			rows = walkthrough.Steps.Select(step => new WalkthroughStepRow(step)).ToArray();
			ShowTitle();
			progressBar.Maximum = rows.Count;
			steps.ItemsSource = rows;
			Expand(rows.FirstOrDefault(row => !row.IsDone));
			UpdateProgress();
			listPage.Visibility = Visibility.Collapsed;
			stepsPage.Visibility = Visibility.Visible;
		}

		void ShowTitle()
		{
			titleText.Text = shown!.Title;
			descriptionText.Text = shown.Description;
		}

		void OnLanguageChanged(object? sender, EventArgs e) => SD.MainThread.InvokeAsyncAndForget(Relocalize);

		/// <summary>Shows the texts in the IDE's language; what is open and done stays.</summary>
		internal void Relocalize()
		{
			if (shown != null)
				ShowTitle();
			foreach (WalkthroughStepRow row in rows)
				row.Relocalize();
			OnChanged(null, EventArgs.Empty);
		}

		void OnChanged(object? sender, EventArgs e)
		{
			if (shown == null || !service.Walkthroughs.Contains(shown)) {
				ShowList(); // also when the add-in of the walkthrough was switched off
				return;
			}
			WalkthroughStepRow? open = current;
			bool wasDone = open?.WasDone ?? false;
			foreach (WalkthroughStepRow row in rows)
				row.Update();
			// The step the user works on is done: go on to the next one that is not. When the user opened a done step, it stays open.
			if (open is { IsDone: true, IsExpanded: true } && !wasDone) {
				WalkthroughStepRow? next = rows.SkipWhile(row => row != open).Concat(rows).FirstOrDefault(row => !row.IsDone);
				Expand(next);
				// The first key the user types completes a step with lines to write: they stay in sight until the next step is done.
				// A button that completes its step by itself opens the window in which the user does what the text says: that text stays
				// too, also in the last step, until the user goes on.
				open.IsExpanded = !open.IsMarking && (open.IsCompletedByAction || next != null && open.ActionCommand == null);
			}
			UpdateProgress();
		}

		void UpdateProgress()
		{
			progressBar.Value = rows.Count(row => row.IsDone);
			progressText.Text = shown!.IsDone ? StringParser.Parse("${res:Walkthrough.Finished}") : WalkthroughCards.ProgressText(shown);
		}

		void Expand(WalkthroughStepRow? step)
		{
			current = step;
			foreach (WalkthroughStepRow row in rows)
				row.IsExpanded = row == step;
		}

		void StepClick(object sender, RoutedEventArgs e)
		{
			var row = (WalkthroughStepRow)((FrameworkElement)sender).DataContext;
			if (row.IsExpanded)
				row.IsExpanded = false;
			else
				Expand(row);
		}

		void BackClick(object sender, RoutedEventArgs e) => ShowList();

		void ShowOnStartPageClick(object sender, RoutedEventArgs e) => WalkthroughCards.IsHidden = showOnStartPage.IsChecked != true;
	}

	/// <summary>A step as <see cref="WalkthroughView"/> shows it.</summary>
	sealed class WalkthroughStepRow : INotifyPropertyChanged
	{
		readonly WalkthroughStepItem step;
		bool isExpanded;

		public WalkthroughStepRow(WalkthroughStepItem step)
		{
			this.step = step;
			WasDone = step.IsDone;
			if (step.PicturePath is { } path) {
				var picture = new BitmapImage();
				picture.BeginInit();
				picture.CacheOption = BitmapCacheOption.OnLoad;
				picture.UriSource = new Uri(path);
				picture.EndInit();
				Picture = picture;
			}
		}

		public event PropertyChangedEventHandler? PropertyChanged;

		public string Title => step.Title;
		public string Text => step.Text;
		public string? ActionText => step.ActionText;
		public ICommand? ActionCommand => step.ActionCommand;
		public bool IsCompletedByAction => step.IsCompletedByAction;
		public Visibility ActionVisibility => ActionCommand != null ? Visibility.Visible : Visibility.Collapsed;
		public ImageSource? Picture { get; }
		public Visibility PictureVisibility => Picture != null ? Visibility.Visible : Visibility.Collapsed;
		public string PictureDescription => step.PictureDescription;
		public string MarkText => StringParser.Parse(IsDone ? "${res:Walkthrough.MarkNotDone}" : "${res:Walkthrough.MarkDone}");

		public bool IsDone {
			get => step.IsDone;
			set {
				IsMarking = true;
				step.IsDone = value;
				IsMarking = false;
			}
		}

		/// <summary>The user clicks the circle now, so that it is not the step's condition that changes <see cref="IsDone"/>.</summary>
		public bool IsMarking { get; private set; }

		/// <summary>Whether it was done when the view last looked.</summary>
		public bool WasDone { get; private set; }

		public bool IsExpanded {
			get => isExpanded;
			set {
				if (isExpanded == value)
					return;
				isExpanded = value;
				Raise(nameof(IsExpanded));
				Raise(nameof(BodyVisibility));
			}
		}

		public Visibility BodyVisibility => isExpanded ? Visibility.Visible : Visibility.Collapsed;

		public void Update()
		{
			if (WasDone == IsDone)
				return;
			WasDone = IsDone;
			Raise(nameof(IsDone));
			Raise(nameof(MarkText));
		}

		public void Relocalize()
		{
			foreach (string property in new[] { nameof(Title), nameof(Text), nameof(ActionText), nameof(PictureDescription), nameof(MarkText) })
				Raise(property);
		}

		void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
	}
}
