using System.Windows;
using System.Windows.Controls;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>A column of check boxes in the look of the theme. The styles that WPF gives the boxes of such a column are based on no
	/// other style, so the boxes would be white in a dark theme.</summary>
	public class ThemedCheckBoxColumn : DataGridCheckBoxColumn
	{
		public ThemedCheckBoxColumn()
		{
			ElementStyle = CreateStyle(isEditing: false);
			EditingElementStyle = CreateStyle(isEditing: true);
		}

		static Style CreateStyle(bool isEditing)
		{
			var style = new Style(typeof(CheckBox), Application.Current?.TryFindResource(typeof(CheckBox)) as Style);
			style.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center));
			style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top));
			if (!isEditing) {
				// A click goes to the cell, which begins to edit.
				style.Setters.Add(new Setter(UIElement.IsHitTestVisibleProperty, false));
				style.Setters.Add(new Setter(UIElement.FocusableProperty, false));
			}
			return style;
		}
	}
}
