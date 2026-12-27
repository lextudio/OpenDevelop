#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// A place in the IDE's own user interface that shows elements of add-ins, one after the other. Each slot of a place gets elements of
	/// its own, so a place can be shown more than once, and a slot also shows what is added to its place later.
	/// </summary>
	public sealed class AddInSlot : StackPanel
	{
		/// <summary>The right end of the main window's menu row, or of its title bar on macOS.</summary>
		public const string TitleBar = "TitleBar";
		/// <summary>Beside the buttons of the Start Page.</summary>
		public const string StartPage = "StartPage";

		static readonly List<(string Place, Func<FrameworkElement> Create)> elements = new();
		static event Action<string, Func<FrameworkElement>>? Added;

		string place = "";

		public AddInSlot()
		{
			Orientation = Orientation.Horizontal;
			Loaded += (_, _) => {
				Added -= OnAdded;
				Added += OnAdded;
				Fill();
			};
			Unloaded += (_, _) => Added -= OnAdded;
		}

		/// <summary>One of the constants of this class.</summary>
		public string Place {
			get => place;
			set {
				place = value;
				Fill();
			}
		}

		/// <summary>Adds an element to a place. On the main thread.</summary>
		/// <param name="create">Makes the element for one slot.</param>
		public static void Add(string place, Func<FrameworkElement> create)
		{
			ArgumentNullException.ThrowIfNull(place);
			ArgumentNullException.ThrowIfNull(create);
			elements.Add((place, create));
			Added?.Invoke(place, create);
		}

		readonly HashSet<Func<FrameworkElement>> shown = new();

		void Fill()
		{
			foreach (var element in elements.Where(element => element.Place == place))
				Show(element.Create);
		}

		void OnAdded(string to, Func<FrameworkElement> create)
		{
			if (to == place)
				Show(create);
		}

		void Show(Func<FrameworkElement> create)
		{
			if (shown.Add(create))
				Children.Add(create());
		}
	}
}
