using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ICSharpCode.WpfDesign.XamlDom;

namespace ICSharpCode.WpfDesign.SurfaceHost
{
	/// <summary>
	/// Gives the live elements the data context that <c>d:DataContext</c> names, so that bindings show something in the designer.
	/// The document model keeps the attribute as it is; nothing here is written back.
	/// </summary>
	static class DesignTimeDataContext
	{
		/// <summary>Applies every <c>d:DataContext</c> of the document, before the first layout.</summary>
		/// <returns>What could not be created, one message for each element.</returns>
		public static IReadOnlyList<string> Apply(DesignContext context)
		{
			var errors = new List<string>();
			if (context.RootItem?.View is FrameworkElement root)
				Visit(root, context.Services.Component, errors);
			return errors;
		}

		// The live tree and not the items' property collections: those list only properties that somebody has asked for already.
		static void Visit(DependencyObject element, IComponentService components, List<string> errors)
		{
			if (components.GetDesignItem(element) is { } item)
			{
				var property = item.Properties.GetAttachedProperty(DesignTimeProperties.DataContextProperty);
				if (property.IsSet)
					ApplyTo(item, property, errors);
			}
			foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().ToList())
				Visit(child, components, errors);
		}

		static void ApplyTo(DesignItem item, DesignItemProperty property, List<string> errors)
		{
			if (item.View is not FrameworkElement element)
				return;
			try
			{
				var data = property.Value?.Component is DesignInstanceExtension instance ? instance.CreateInstance() : property.ValueOnInstance;
				// As in Visual Studio, the design-time context stands in for the one the element has at run time.
				if (data != null)
					element.DataContext = data;
			}
			catch (Exception e)
			{
				// The project's own constructor ran; what it throws must not cost the user the design.
				errors.Add($"The design-time data context of {item.ComponentType?.Name} could not be created: {e.GetBaseException().Message}");
			}
		}
	}
}
