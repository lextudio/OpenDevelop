using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// An element of the live visual tree, with the elements under it that the current filter shows. The tree shows the same object
	/// for as long as the program's element is there (<see cref="Merge"/>), so what the user did with its row stays.
	/// </summary>
	public sealed class LiveElement : INotifyPropertyChanged
	{
		bool isExpanded;
		bool isSelected;

		public int Id { get; init; }
		public string Type { get; init; }
		public string FullType { get; init; }
		public string Name { get; set; }
		/// <summary>The XAML that made it: a file path, or a pack URI when the build recorded no path; null when not known.</summary>
		public string File { get; set; }
		public int Line { get; set; }
		public LiveElement Parent { get; private set; }
		public ObservableCollection<LiveElement> Children { get; } = new ObservableCollection<LiveElement>();
		public string Text => string.IsNullOrEmpty(Name) ? Type : Type + " \"" + Name + "\"";

		/// <summary>Whether its row is expanded; the row follows it, and it the row.</summary>
		public bool IsExpanded {
			get => isExpanded;
			set {
				if (isExpanded != value) {
					isExpanded = value;
					Changed(nameof(IsExpanded));
				}
			}
		}

		/// <summary>Whether its row is selected; the row follows it, and it the row.</summary>
		public bool IsSelected {
			get => isSelected;
			set {
				if (isSelected != value) {
					isSelected = value;
					Changed(nameof(IsSelected));
				}
			}
		}

		public event PropertyChangedEventHandler PropertyChanged;

		void Changed(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

		/// <summary>The elements and all under them, each before its children.</summary>
		public static IEnumerable<LiveElement> Flatten(IEnumerable<LiveElement> elements)
			=> elements.SelectMany(e => new[] { e }.Concat(Flatten(e.Children)));

		/// <summary>
		/// Makes the shown elements those just read, and changes only what is different: an element that is still there keeps its
		/// object, or, under another parent, whether it was expanded. The selected element stays selected; when it is gone nothing
		/// is selected, instead of the parent WPF would choose.
		/// </summary>
		public static void Merge(ObservableCollection<LiveElement> shown, IReadOnlyList<LiveElement> read)
		{
			var before = Flatten(shown).ToList();
			var expanded = before.Where(e => e.IsExpanded).Select(e => e.Id).ToHashSet();
			var selected = before.FirstOrDefault(e => e.IsSelected)?.Id;
			MergeLevel(shown, read, null, expanded);
			if (selected is { } id && Flatten(shown).FirstOrDefault(e => e.Id == id) is { } still)
				still.IsSelected = true;
		}

		static void MergeLevel(ObservableCollection<LiveElement> shown, IReadOnlyList<LiveElement> read, LiveElement parent, HashSet<int> expanded)
		{
			var ids = read.Select(e => e.Id).ToHashSet();
			for (var i = shown.Count - 1; i >= 0; i--) {
				if (!ids.Contains(shown[i].Id))
					Take(shown, i);
			}
			var kept = shown.Select(e => e.Id).ToHashSet();
			for (var i = 0; i < read.Count; i++) {
				var element = read[i];
				if (!kept.Contains(element.Id)) {
					element.Parent = parent;
					foreach (var added in Flatten(new[] { element })) {
						added.IsExpanded = expanded.Contains(added.Id);
						foreach (var child in added.Children)
							child.Parent = added;
					}
					shown.Insert(i, element);
					continue;
				}
				if (shown[i].Id != element.Id) {
					var from = i + 1;
					while (shown[from].Id != element.Id)
						from++;
					shown.Insert(i, Take(shown, from));
				}
				var same = shown[i];
				if (same.Name != element.Name) {
					same.Name = element.Name;
					same.Changed(nameof(Text));
				}
				same.File = element.File;
				same.Line = element.Line;
				MergeLevel(same.Children, element.Children, same, expanded);
			}
		}

		/// <summary>Removes the element; without a selection in it, because WPF selects the parent of a selected row that goes.</summary>
		static LiveElement Take(ObservableCollection<LiveElement> shown, int index)
		{
			var element = shown[index];
			foreach (var inside in Flatten(new[] { element }))
				inside.IsSelected = false;
			shown.RemoveAt(index);
			return element;
		}
	}

	/// <summary>A property of the selected element, as the Live Property Explorer lists it.</summary>
	public sealed class LiveProperty : INotifyPropertyChanged
	{
		string text;

		public string Name { get; init; }
		public string Owner { get; init; }
		public string Type { get; init; }
		/// <summary>The value in the program.</summary>
		public string Value { get; private set; }
		public string Source { get; private set; }
		public bool ReadOnly { get; init; }
		public bool Attached { get; init; }
		public string DisplayName => Attached ? Owner + "." + Name : Name;

		/// <summary>What the value's box shows: the value, or what the user has typed and not yet set.</summary>
		public string Text {
			get => text;
			set {
				if (text != value) {
					text = value;
					PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
				}
			}
		}

		public bool IsBeingTyped => (Text ?? string.Empty) != (Value ?? string.Empty);

		public event PropertyChangedEventHandler PropertyChanged;

		public LiveProperty(string value, string source)
		{
			Value = text = value;
			Source = source;
		}

		/// <summary>Takes the value the program has now; a value being typed stays in the box.</summary>
		public void Update(string value, string source)
		{
			var typed = IsBeingTyped;
			Value = value;
			if (!typed)
				Text = value;
			if (Source != source) {
				Source = source;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Source)));
			}
		}

		/// <summary>Takes the value the program made of the typed text, and shows it.</summary>
		public void Set(string value)
		{
			Value = value;
			Text = value;
		}

		/// <summary>
		/// Makes the shown properties of an element those just read. Rows stay where they are, also when a value becomes a local one,
		/// so the list does not jump while the user reads or types in it.
		/// </summary>
		public static void Merge(ObservableCollection<LiveProperty> shown, IReadOnlyList<LiveProperty> read)
		{
			var values = new Dictionary<string, LiveProperty>();
			foreach (var property in read)
				values.TryAdd(property.DisplayName, property);
			for (var i = shown.Count - 1; i >= 0; i--) {
				if (values.Remove(shown[i].DisplayName, out var now))
					shown[i].Update(now.Value, now.Source);
				else
					shown.RemoveAt(i);
			}
			foreach (var property in read) {
				if (values.Remove(property.DisplayName))
					shown.Add(property);
			}
		}
	}
}
