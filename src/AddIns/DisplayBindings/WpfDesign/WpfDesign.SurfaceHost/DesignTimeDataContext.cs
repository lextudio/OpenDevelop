using System;
using System.Collections;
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
		/// <summary>How many items a <c>d:DesignInstance</c> with <c>CreateList=True</c> shows.</summary>
		const int ListLength = 3;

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
				var data = property.Value?.Component is DesignInstanceExtension instance ? Create(instance) : property.ValueOnInstance;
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

		/// <summary>An instance of the type, or nothing: without <c>IsDesignTimeCreatable</c> the author did not allow the designer to
		/// run the type's constructor. (Visual Studio then shows a substitute without values, which looks the same.)</summary>
		static object? Create(DesignInstanceExtension instance)
		{
			if (instance.Type == null || !instance.IsDesignTimeCreatable)
				return null;
			if (!instance.CreateList)
				return Activator.CreateInstance(instance.Type);
			var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(instance.Type))!;
			for (var i = 0; i < ListLength; i++)
				list.Add(Activator.CreateInstance(instance.Type));
			return list;
		}
	}
}
