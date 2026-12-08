using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Hosts margins of a text view outside AvalonEdit's own left margins (right, top, bottom, bottom-right corner); an
	/// editor offers it through its text view's services.
	/// </summary>
	public interface ITextViewMarginHost
	{
		void AddMargin(TextViewMarginContainer container, FrameworkElement margin);
		void RemoveMargin(FrameworkElement margin);
	}

	/// <summary>
	/// An extension's text view margin (<see cref="TextViewMarginProvider"/>) in one editor: attached, it renders the
	/// provider's content like a tool window's in the editor's margin container; detached, it removes and disposes it.
	/// </summary>
	public sealed class ExtensionTextViewMargin : ITextEditorExtension
	{
		/// <summary>Creates a margin's session; installed at startup next to the tool window one.</summary>
		public static Func<Type, TextViewMarginTarget, CancellationToken, Task<ToolWindowSession>> SessionFactory { get; set; }

		TextArea textArea;
		ITextViewMarginHost host;
		ExtensionToolWindowPad content;

		public ExtensionTextViewMargin(Type providerType, TextViewMarginContainer container)
		{
			ProviderType = providerType ?? throw new ArgumentNullException(nameof(providerType));
			Container = container;
		}

		public Type ProviderType { get; }

		public TextViewMarginContainer Container { get; }

		/// <summary>The names (provider full type names) of the extension margins this one goes before, and after.</summary>
		public IReadOnlyList<string> Before { get; init; } = Array.Empty<string>();
		public IReadOnlyList<string> After { get; init; } = Array.Empty<string>();

		/// <summary>A fixed size across the container (a Pixel GridCellLength), or null to size to the content.</summary>
		public double? Length { get; init; }

		/// <summary>A share of the width a Top or Bottom container leaves (a Star GridCellLength), or null.</summary>
		public double? Star { get; init; }

		/// <summary>
		/// Gives <paramref name="element"/> its size along <paramref name="container"/>, as VS's margin grid cells: a fixed
		/// <paramref name="length"/> is its width (margins sit side by side, Top and Bottom ones left to right), and a
		/// <paramref name="star"/> weight shares the width a <see cref="MarginRowPanel"/> leaves.
		/// </summary>
		public static void ApplyLength(FrameworkElement element, TextViewMarginContainer container, double? length, double? star = null)
		{
			if (length is { } value)
				element.Width = value;
			else if (star is { } weight && (container == TextViewMarginContainer.Top || container == TextViewMarginContainer.Bottom))
				MarginRowPanel.SetStar(element, weight);
		}

		string Name => ProviderType.FullName;

		/// <summary>
		/// The extension margins among <paramref name="margins"/> in the order their Before/After constraints give, the
		/// others keeping their relative order; with a cycle, the given order.
		/// </summary>
		public static IReadOnlyList<ExtensionTextViewMargin> Order(IReadOnlyList<ExtensionTextViewMargin> margins)
		{
			var byName = margins.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.ToList());
			// Edges first -> second.
			var after = margins.ToDictionary(m => m, _ => new HashSet<ExtensionTextViewMargin>());
			void Edge(ExtensionTextViewMargin first, ExtensionTextViewMargin second)
			{
				if (first != second)
					after[first].Add(second);
			}
			foreach (ExtensionTextViewMargin margin in margins) {
				foreach (string name in margin.Before)
					if (byName.TryGetValue(name, out var others))
						others.ForEach(o => Edge(margin, o));
				foreach (string name in margin.After)
					if (byName.TryGetValue(name, out var others))
						others.ForEach(o => Edge(o, margin));
			}
			var result = new List<ExtensionTextViewMargin>();
			var remaining = margins.ToList();
			while (remaining.Count > 0) {
				// The first margin (in the given order) that no remaining margin must precede.
				ExtensionTextViewMargin next = remaining.FirstOrDefault(m => !remaining.Any(o => after[o].Contains(m)));
				if (next == null)
					return margins; // a cycle
				result.Add(next);
				remaining.Remove(next);
			}
			return result;
		}

		// Puts the extension margins of a container in their order, in the slots they already occupy.
		static void Reorder(IList<UIElement> children)
		{
			var slots = new List<int>();
			var margins = new List<ExtensionTextViewMargin>();
			for (int i = 0; i < children.Count; i++) {
				if (children[i] is FrameworkElement { Tag: ExtensionTextViewMargin margin }) {
					slots.Add(i);
					margins.Add(margin);
				}
			}
			IReadOnlyList<ExtensionTextViewMargin> ordered = Order(margins);
			if (ordered.SequenceEqual(margins))
				return;
			for (int i = slots.Count - 1; i >= 0; i--)
				children.RemoveAt(slots[i]);
			for (int i = 0; i < slots.Count; i++)
				children.Insert(slots[i], ordered[i].Element);
		}

		/// <summary>The rendered margin while attached.</summary>
		public FrameworkElement Element { get; private set; }

		public void Attach(ITextEditor editor)
		{
			var factory = SessionFactory ?? throw new InvalidOperationException("No extension text view margin session factory is installed.");
			textArea = editor.GetService(typeof(TextArea)) as TextArea;
			if (textArea == null)
				return; // not an AvalonEdit editor: no margin container
			if (Container != TextViewMarginContainer.Left) {
				host = textArea.TextView.GetService(typeof(ITextViewMarginHost)) as ITextViewMarginHost;
				if (host == null) {
					textArea = null;
					return; // an editor without the other containers
				}
			}
			var target = new TextViewMarginTarget(editor.FileName?.ToString());
			content = new ExtensionToolWindowPad(ProviderType, cancellationToken => factory(ProviderType, target, cancellationToken));
			Element = (FrameworkElement)content.Control;
			Element.Tag = this;
			ApplyLength(Element, Container, Length, Star);
			if (Container == TextViewMarginContainer.Left) {
				textArea.LeftMargins.Add(Element);
				Reorder(textArea.LeftMargins);
			} else {
				host.AddMargin(Container, Element);
				if (Element.Parent is Panel panel)
					Reorder(new UIElementList(panel.Children));
			}
		}

		public void Detach()
		{
			if (Element != null) {
				if (host != null)
					host.RemoveMargin(Element);
				else
					textArea?.LeftMargins.Remove(Element);
			}
			host = null;
			content?.Dispose();
			content = null;
			Element = null;
			textArea = null;
		}
	}

	// A panel's children as an IList, for reordering them in place.
	sealed class UIElementList : System.Collections.ObjectModel.Collection<UIElement>
	{
		readonly UIElementCollection children;

		public UIElementList(UIElementCollection children) : base(children.Cast<UIElement>().ToList()) => this.children = children;

		protected override void InsertItem(int index, UIElement item)
		{
			base.InsertItem(index, item);
			children.Insert(index, item);
		}

		protected override void RemoveItem(int index)
		{
			base.RemoveItem(index);
			children.RemoveAt(index);
		}
	}

	/// <summary>
	/// Lays margins out left to right, as a row of VS's margin grid cells: a margin with a <see cref="StarProperty"/>
	/// weight shares the width the others leave, the others take their own (fixed or content) width; each is as tall as
	/// the row.
	/// </summary>
	public sealed class MarginRowPanel : Panel
	{
		public static readonly DependencyProperty StarProperty = DependencyProperty.RegisterAttached("Star", typeof(double), typeof(MarginRowPanel),
			new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

		/// <summary>The margin's share of the leftover width; 0 for none.</summary>
		public static double GetStar(UIElement element) => (double)element.GetValue(StarProperty);

		public static void SetStar(UIElement element, double value) => element.SetValue(StarProperty, value);

		protected override Size MeasureOverride(Size availableSize)
		{
			double width = 0, height = 0;
			foreach (UIElement child in InternalChildren) {
				child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
				width += child.DesiredSize.Width;
				height = Math.Max(height, child.DesiredSize.Height);
			}
			return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
		}

		protected override Size ArrangeOverride(Size finalSize)
		{
			double fixedWidth = 0, weights = 0;
			foreach (UIElement child in InternalChildren) {
				double star = GetStar(child);
				if (star > 0)
					weights += star;
				else
					fixedWidth += child.DesiredSize.Width;
			}
			double leftover = Math.Max(0, finalSize.Width - fixedWidth);
			double x = 0;
			foreach (UIElement child in InternalChildren) {
				double star = GetStar(child);
				double width = star > 0 ? leftover * star / weights : child.DesiredSize.Width;
				child.Arrange(new Rect(x, 0, width, finalSize.Height));
				x += width;
			}
			return finalSize;
		}
	}
}
