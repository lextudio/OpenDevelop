using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace OpenDevelop.Extensibility.ToolWindows
{
	/// <summary>
	/// A list for a remote control's data context (VS's ObservableList): an <see cref="ObservableCollection{T}"/> that
	/// also adds, inserts and removes ranges, each as one change, so the IDE's copy follows in one step.
	/// </summary>
	public class ObservableList<T> : ObservableCollection<T>
	{
		public ObservableList()
		{
		}

		public ObservableList(List<T> list)
			: base(list)
		{
		}

		public ObservableList(IEnumerable<T> collection)
			: base(collection)
		{
		}

		public void AddRange(IEnumerable<T> items) => InsertRange(Count, items);

		public void AddRange(IList<T> items) => InsertRange(Count, (IEnumerable<T>)items);

		public void InsertRange(int index, IList<T> items) => InsertRange(index, (IEnumerable<T>)items);

		public void InsertRange(int index, IEnumerable<T> items)
		{
			if (items == null)
				throw new ArgumentNullException(nameof(items));
			if (index < 0 || index > Count)
				throw new ArgumentOutOfRangeException(nameof(index));
			CheckReentrancy();
			List<T> added = items.ToList();
			if (added.Count == 0)
				return;
			for (int i = 0; i < added.Count; i++)
				Items.Insert(index + i, added[i]);
			Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, added, index));
		}

		public void RemoveRange(int index, int count)
		{
			if (index < 0 || count < 0 || index + count > Count)
				throw new ArgumentOutOfRangeException(nameof(index));
			CheckReentrancy();
			if (count == 0)
				return;
			List<T> removed = Items.Skip(index).Take(count).ToList();
			for (int i = 0; i < count; i++)
				Items.RemoveAt(index);
			Raise(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
		}

		void Raise(NotifyCollectionChangedEventArgs change)
		{
			OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
			OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
			OnCollectionChanged(change);
		}
	}
}
