using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;

namespace ICSharpCode.SharpDevelop.Gui.OptionPanels
{
	/// <summary>
	/// The entries of a drop-down for a project property. The project's own value is always one of them, as it stands, so that a value
	/// the list does not know is shown and stays: a ComboBox answers such a value with an empty selection, which would be saved.
	/// Bind ItemsSource to <see cref="Items"/> and SelectedValue to <see cref="Selected"/>.
	/// </summary>
	public sealed class ProjectValueChoice : INotifyPropertyChanged
	{
		readonly ProjectOptionPanel.ProjectProperty<string> property;

		public ProjectValueChoice(ProjectOptionPanel.ProjectProperty<string> property, IEnumerable<KeyItemPair> entries)
		{
			this.property = property ?? throw new ArgumentNullException(nameof(property));
			Items = new ObservableCollection<KeyItemPair>(WithValue(entries.ToList(), property.Value));
			property.PropertyChanged += (_, e) => {
				if (e.PropertyName != nameof(property.Value))
					return;
				KeyItemPair otherCase = null;
				if (!string.IsNullOrEmpty(property.Value) && !Items.Any(i => i.Key == property.Value)) {
					otherCase = Items.FirstOrDefault(i => string.Equals(i.Key, property.Value, StringComparison.OrdinalIgnoreCase));
					Items.Insert(otherCase == null ? Items.Count : Items.IndexOf(otherCase), new KeyItemPair(property.Value, otherCase?.DisplayValue ?? property.Value));
				}
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
				// Only now that the list has selected the new entry; it would lose its selection with the entry.
				if (otherCase != null)
					Items.Remove(otherCase);
			};
		}

		public event PropertyChangedEventHandler PropertyChanged;

		public ObservableCollection<KeyItemPair> Items { get; }

		public string Selected {
			get => property.Value;
			// The list says null when it has nothing selected, for example while its entries change.
			set {
				if (value != null)
					property.Value = value;
			}
		}

		/// <summary>
		/// <paramref name="entries"/> with <paramref name="value"/> among them: in place of the entry that differs only in case, else at the end.
		/// </summary>
		public static IReadOnlyList<KeyItemPair> WithValue(IReadOnlyList<KeyItemPair> entries, string value)
		{
			if (string.IsNullOrEmpty(value))
				return entries;
			var result = entries.Select(e => string.Equals(e.Key, value, StringComparison.OrdinalIgnoreCase) ? new KeyItemPair(value, e.DisplayValue) : e).ToList();
			if (!result.Any(e => e.Key == value))
				result.Add(new KeyItemPair(value, value));
			return result;
		}
	}
}
