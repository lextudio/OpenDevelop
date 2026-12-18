using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.SharpDevelop.Gui.OptionPanels
{
	/// <summary>
	/// The values of one MSBuild rule page (<see cref="PropertyPageSnapshot"/>) as Project Options edits them: what the project
	/// file says, what the page now says, and the changes to write. A value left empty removes the property, so the
	/// project's SDK default applies again.
	/// </summary>
	public sealed class RulePageValues
	{
		readonly Dictionary<string, string> loaded = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, string> current = new(StringComparer.OrdinalIgnoreCase);

		public RulePageValues(PropertyPageSnapshot page)
		{
			Page = page ?? throw new ArgumentNullException(nameof(page));
		}

		public PropertyPageSnapshot Page { get; }

		/// <summary>The properties the page shows: visible ones, by category order and then by their order in the rule.</summary>
		public IReadOnlyList<UIPropertySnapshot> Properties => Page.Properties.Where(p => p.IsVisible)
			.OrderBy(p => Page.Categories.FirstOrDefault(c => c.Name == p.Category)?.Order ?? int.MaxValue).ThenBy(p => p.Order).ToArray();

		/// <summary>Reads every property with <paramref name="read"/> (null when the project does not set it).</summary>
		public void Load(Func<UIPropertySnapshot, string> read)
		{
			loaded.Clear();
			current.Clear();
			foreach (var property in Properties) {
				string value = read(property) ?? string.Empty;
				loaded[property.Name] = value;
				current[property.Name] = value;
			}
		}

		public string this[string name] {
			get => current.TryGetValue(name, out string value) ? value : string.Empty;
			set => current[name] = value ?? string.Empty;
		}

		public bool IsDirty => current.Any(kv => !loaded.TryGetValue(kv.Key, out string old) || old != kv.Value);

		/// <summary>The properties to write: the new value, or null to remove the property; read-only ones never change.</summary>
		public IReadOnlyList<(UIPropertySnapshot Property, string Value)> GetChanges()
			=> Properties.Where(p => !p.IsReadOnly && this[p.Name] != (loaded.TryGetValue(p.Name, out string old) ? old : string.Empty))
				.Select(p => (p, this[p.Name].Length == 0 ? null : this[p.Name])).ToArray();

		/// <summary>Takes the current values as the saved ones.</summary>
		public void Accept()
		{
			foreach (var kv in current)
				loaded[kv.Key] = kv.Value;
		}
	}

	/// <summary>
	/// A Project Options tab drawn from an MSBuild rule (<c>PropertyPageSchema</c>), for projects whose language has no panels of
	/// its own, such as those of a project SDK an add-in ships: text, check box and choice editors for the rule's properties.
	/// </summary>
	public sealed class RuleOptionPanel : UserControl, IOptionPanel, ICanBeDirty
	{
		readonly MSBuildBasedProject project;
		readonly RulePageValues values;
		readonly Dictionary<string, Action> refreshers = new(StringComparer.OrdinalIgnoreCase);
		bool loading;

		public RuleOptionPanel(MSBuildBasedProject project, PropertyPageSnapshot page)
		{
			this.project = project ?? throw new ArgumentNullException(nameof(project));
			values = new RulePageValues(page);
			Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = Build() };
		}

		public object Owner { get; set; }

		public object Control => this;

		public bool IsDirty => values.IsDirty;

		public event EventHandler IsDirtyChanged;

		/// <summary>Descriptors for every rule page of <paramref name="project"/>, in page order.</summary>
		public static IReadOnlyList<IOptionPanelDescriptor> DescriptorsFor(MSBuildBasedProject project, IEnumerable<PropertyPageSnapshot> pages)
			=> pages.Where(page => page.ItemType == null && page.Properties.Any(p => p.IsVisible))
				.Select(page => (IOptionPanelDescriptor)new DefaultOptionPanelDescriptor("Rule." + page.Name, page.DisplayName,
					() => new RuleOptionPanel(project, page)))
				.ToArray();

		StackPanel Build()
		{
			var panel = new StackPanel { Margin = new Thickness(12) };
			if (!string.IsNullOrEmpty(values.Page.Description))
				panel.Children.Add(new TextBlock { Text = values.Page.Description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
			string category = null;
			foreach (var property in values.Properties) {
				if (property.Category != category) {
					category = property.Category;
					string title = values.Page.Categories.FirstOrDefault(c => c.Name == category)?.DisplayName;
					if (!string.IsNullOrEmpty(title) && values.Page.Categories.Count > 1)
						panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 4) });
				}
				panel.Children.Add(Editor(property));
				if (!string.IsNullOrEmpty(property.Description))
					panel.Children.Add(new TextBlock {
						Text = property.Description, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 2, 0, 10),
					});
			}
			return panel;
		}

		FrameworkElement Editor(UIPropertySnapshot property)
		{
			string name = property.Name;
			switch (property.Type) {
				case UIPropertyType.Bool: {
					var box = new CheckBox { Content = property.DisplayName, IsEnabled = !property.IsReadOnly, Tag = name };
					box.Click += (_, _) => Set(name, box.IsChecked == true ? "true" : "false");
					refreshers[name] = () => box.IsChecked = string.Equals(Evaluated(name), "true", StringComparison.OrdinalIgnoreCase);
					return box;
				}
				case UIPropertyType.Enum when property.SupportedValues.Count > 0: {
					var combo = new ComboBox { IsEnabled = !property.IsReadOnly, DisplayMemberPath = nameof(SupportedValueSnapshot.DisplayName), ItemsSource = property.SupportedValues, Tag = name };
					combo.SelectionChanged += (_, _) => {
						if (combo.SelectedItem is SupportedValueSnapshot v)
							Set(name, v.Value);
					};
					refreshers[name] = () => combo.SelectedItem = property.SupportedValues.FirstOrDefault(v => string.Equals(v.Value, Evaluated(name), StringComparison.OrdinalIgnoreCase));
					return Labelled(property, combo);
				}
				default: {
					var text = new TextBox { IsReadOnly = property.IsReadOnly, Tag = name };
					text.TextChanged += (_, _) => Set(name, text.Text);
					refreshers[name] = () => text.Text = values[name];
					return Labelled(property, text);
				}
			}
		}

		static FrameworkElement Labelled(UIPropertySnapshot property, FrameworkElement editor)
		{
			var grid = new Grid();
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			var label = new Label { Content = property.DisplayName + ":", Target = editor, Padding = new Thickness(0, 3, 4, 3) };
			Grid.SetColumn(editor, 1);
			grid.Children.Add(label);
			grid.Children.Add(editor);
			return grid;
		}

		// A check box or choice shows the effective value when the project does not set the property.
		string Evaluated(string name) => values[name].Length > 0 ? values[name] : project.GetEvaluatedProperty(name) ?? string.Empty;

		void Set(string name, string value)
		{
			if (loading)
				return;
			bool wasDirty = values.IsDirty;
			values[name] = value;
			if (wasDirty != values.IsDirty)
				IsDirtyChanged?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>The value the page shows for <paramref name="name"/>: the project's own, empty when it does not set it.</summary>
		public string GetValue(string name) => values[name];

		/// <summary>Types <paramref name="value"/> into the property's editor (tests drive the page through it).</summary>
		public void SetValue(string name, string value)
		{
			var editor = FindEditor((DependencyObject)Content, name) ?? throw new ArgumentException("The page has no property " + name, nameof(name));
			switch (editor) {
				case TextBox text: text.Text = value; break;
				case CheckBox box: box.IsChecked = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase); Set(name, box.IsChecked == true ? "true" : "false"); break;
				case ComboBox combo: combo.SelectedItem = combo.Items.OfType<SupportedValueSnapshot>().FirstOrDefault(v => v.Value == value); break;
			}
		}

		static FrameworkElement FindEditor(DependencyObject parent, string name)
		{
			foreach (object child in LogicalTreeHelper.GetChildren(parent)) {
				if (child is FrameworkElement element && name.Equals(element.Tag as string, StringComparison.Ordinal))
					return element;
				if (child is DependencyObject d && FindEditor(d, name) is { } found)
					return found;
			}
			return null;
		}

		public void LoadOptions()
		{
			loading = true;
			try {
				values.Load(p => project.GetUnevalatedProperty(p.Name));
				foreach (var refresh in refreshers.Values)
					refresh();
			} finally {
				loading = false;
			}
			IsDirtyChanged?.Invoke(this, EventArgs.Empty);
		}

		public bool SaveOptions()
		{
			foreach (var (property, value) in values.GetChanges()) {
				var location = property.Storage == ProjectPropertyStorage.UserFile ? PropertyStorageLocations.UserFile : PropertyStorageLocations.Base;
				project.SetProperty(null, null, property.Name, value, location, true);
			}
			values.Accept();
			IsDirtyChanged?.Invoke(this, EventArgs.Empty);
			return true;
		}
	}
}
