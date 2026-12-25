using System;
using System.Collections.Generic;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>An entry of the context menu of a row in the Properties pad.</summary>
public sealed record PropertyRowCommand(string Text, Action Execute);

/// <summary>
/// Implemented by an object shown in the Properties pad that has commands for a single property, such as making its value a
/// resource. The pad asks each time the menu of a row opens; without commands there is no menu.
/// </summary>
public interface IPropertyRowCommands
{
    IReadOnlyList<PropertyRowCommand> GetPropertyCommands(string propertyName);
}
