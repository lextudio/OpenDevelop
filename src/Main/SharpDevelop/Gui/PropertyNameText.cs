#nullable enable
using System;

using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>The name of a property or an event with the searched text marked. The base class throws when the name does not have that text, and
/// a row whose name does not match is still there while the grid takes over a new search.</summary>
public sealed class PropertyNameText : TrimmedTextBlock
{
	protected override void HighlightedTextChanged(string oldValue, string newValue)
		=> base.HighlightedTextChanged(oldValue, !String.IsNullOrEmpty(newValue) && Text.Contains(newValue, StringComparison.InvariantCultureIgnoreCase) ? newValue : null!);
}
