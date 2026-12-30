#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop.Gui
{
	public enum StepState { Waiting, Running, Done }

	/// <summary>One step of a long work.</summary>
	public sealed class Step : INotifyPropertyChanged
	{
		readonly Stopwatch watch = new();

		internal Step(string text) => Text = text;

		public event PropertyChangedEventHandler? PropertyChanged;

		public string Text { get; }

		public StepState State { get; private set; }

		/// <summary>What the step does now, such as the file; empty when it does not say so.</summary>
		public string Detail { get; private set; } = "";

		/// <summary>How long it runs or ran; empty before it begins.</summary>
		public string Time => State == StepState.Waiting ? "" : watch.Elapsed.ToString(watch.Elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");

		internal void Set(StepState state)
		{
			State = state;
			if (state == StepState.Running)
				watch.Restart();
			else
				Stop();
			if (state == StepState.Done)
				Say("");
			Tell(nameof(State));
			TellTime();
		}

		internal void Say(string detail)
		{
			Detail = detail;
			Tell(nameof(Detail));
		}

		internal void Stop() => watch.Stop();

		internal void TellTime() => Tell(nameof(Time));

		void Tell(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
	}

	/// <summary>Shows the steps of a long work: those that are done, the running one with its time, and those to come when they are known.</summary>
	public sealed partial class StepList : UserControl
	{
		readonly ObservableCollection<Step> steps = new();
		readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

		public StepList()
		{
			InitializeComponent();
			items.ItemsSource = steps;
			timer.Tick += (_, _) => Running?.TellTime();
			// A closed window must not be kept by the timer
			Unloaded += (_, _) => timer.Stop();
			Loaded += (_, _) => timer.IsEnabled = Running != null;
		}

		public IReadOnlyList<Step> Steps => steps;

		Step? Running => steps.FirstOrDefault(step => step.State == StepState.Running);

		/// <summary>Begins anew.</summary>
		/// <param name="expected">The steps to come, as far as they are known.</param>
		public void Reset(IEnumerable<string>? expected = null)
		{
			steps.Clear();
			foreach (string text in expected ?? Array.Empty<string>())
				steps.Add(new Step(text));
			progress.Visibility = Visibility.Visible;
			progress.IsIndeterminate = true;
		}

		/// <summary>The running step is done and this one begins.</summary>
		public void Begin(string text)
		{
			if (Running?.Text == text)
				return;
			Running?.Set(StepState.Done);
			var next = steps.FirstOrDefault(step => step.State == StepState.Waiting && step.Text == text);
			if (next == null)
				steps.Add(next = new Step(text));
			next.Set(StepState.Running);
			progress.IsIndeterminate = true;
			timer.Start();
		}

		/// <param name="total">0 when nobody knows how much there is.</param>
		public void Report(string detail, int done, int total)
		{
			Running?.Say(detail);
			progress.IsIndeterminate = total <= 0;
			progress.Maximum = Math.Max(total, 1);
			progress.Value = done;
		}

		/// <summary>The work has ended. After a failure the step that failed gets no tick.</summary>
		public void End(bool isDone)
		{
			timer.Stop();
			if (isDone)
				Running?.Set(StepState.Done);
			else
				Running?.Stop();
			progress.Visibility = Visibility.Collapsed;
		}
	}
}
