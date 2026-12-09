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
		/// The name a margin that is no extension margin answers to in Before and After (VS's MarginPlacement.KnownValues,
		/// for example <c>Glyph</c>); an editor sets it on its own margins. AvalonEdit's line number and folding margins
		/// are <c>LineNumber</c> and <c>Outlining</c> without it.
		/// </summary>
		public static readonly DependencyProperty MarginNameProperty = DependencyProperty.RegisterAttached("MarginName", typeof(string), typeof(ExtensionTextViewMargin));

		public static string GetMarginName(UIElement element) => (string)element.GetValue(MarginNameProperty);

		public static void SetMarginName(UIElement element, string value) => element.SetValue(MarginNameProperty, value);

		/// <summary>The name of a margin that is no extension margin, or null.</summary>
		public static string BuiltInName(UIElement element)
		{
			if (GetMarginName(element) is { Length: > 0 } name)
				return name;
			return element switch {
				ICSharpCode.AvalonEdit.Editing.LineNumberMargin => OpenDevelop.Extensibility.Editor.MarginPlacement.KnownValues.LineNumber.Name,
				ICSharpCode.AvalonEdit.Folding.FoldingMargin => OpenDevelop.Extensibility.Editor.MarginPlacement.KnownValues.Outlining.Name,
				_ => null,
			};
		}

		/// <summary>
		/// The extension margins among <paramref name="margins"/> in the order their Before/After constraints give, the
		/// others keeping their relative order; with a cycle, the given order.
		/// </summary>
		public static IReadOnlyList<ExtensionTextViewMargin> Order(IReadOnlyList<ExtensionTextViewMargin> margins)
			=> Sort(margins, m => m.Name, m => m.Before, m => m.After, _ => false);

		/// <summary>
		/// The children of a margin container in order: the extension margins (an element whose Tag is one) where their
		/// Before/After constraints put them, among each other and among the container's other margins, which keep their
		/// own order and are named by <see cref="BuiltInName"/>; unconstrained ones keep their place. With a cycle, the
		/// given order.
		/// </summary>
		public static IReadOnlyList<UIElement> Arrange(IReadOnlyList<UIElement> children)
		{
			static ExtensionTextViewMargin Extension(UIElement e) => (e as FrameworkElement)?.Tag as ExtensionTextViewMargin;
			return Sort(children,
				e => Extension(e)?.Name ?? BuiltInName(e),
				e => Extension(e)?.Before ?? Array.Empty<string>(),
				e => Extension(e)?.After ?? Array.Empty<string>(),
				e => Extension(e) == null);
		}

		// A stable topological sort: each step takes the first node (in the given order) that no remaining node must
		// precede. Fixed nodes keep their relative order.
		static IReadOnlyList<T> Sort<T>(IReadOnlyList<T> nodes, Func<T, string> nameOf, Func<T, IEnumerable<string>> before, Func<T, IEnumerable<string>> after, Func<T, bool> isFixed) where T : class
		{
			var byName = nodes.Where(n => nameOf(n) != null).GroupBy(nameOf).ToDictionary(g => g.Key, g => g.ToList());
			// Edges first -> second.
			var successors = nodes.ToDictionary(n => n, _ => new HashSet<T>());
			void Edge(T first, T second)
			{
				if (first != second)
					successors[first].Add(second);
			}
			T previousFixed = null;
			foreach (T node in nodes) {
				foreach (string name in before(node))
					if (name != null && byName.TryGetValue(name, out var others))
						others.ForEach(o => Edge(node, o));
				foreach (string name in after(node))
					if (name != null && byName.TryGetValue(name, out var others))
						others.ForEach(o => Edge(o, node));
				if (isFixed(node)) {
					if (previousFixed != null)
						Edge(previousFixed, node);
					previousFixed = node;
				}
			}
			var result = new List<T>();
			var remaining = nodes.ToList();
			while (remaining.Count > 0) {
				T next = remaining.FirstOrDefault(n => !remaining.Any(o => successors[o].Contains(n)));
				if (next == null)
					return nodes; // a cycle
				result.Add(next);
				remaining.Remove(next);
			}
			return result;
		}

		// Puts a container's children in the order Arrange gives, moving only the extension margins.
		static void Reorder(IList<UIElement> children)
		{
			IReadOnlyList<UIElement> ordered = Arrange(children.ToList());
			if (ordered.SequenceEqual(children))
				return;
			for (int i = children.Count - 1; i >= 0; i--)
				if (children[i] is FrameworkElement { Tag: ExtensionTextViewMargin })
					children.RemoveAt(i);
			// What is left are the other margins, in their order; the extension ones go back in at their final indexes.
			for (int i = 0; i < ordered.Count; i++)
				if (ordered[i] is FrameworkElement { Tag: ExtensionTextViewMargin })
					children.Insert(i, ordered[i]);
		}

		// A margin the editor adds later (line numbers switched on) may be one an extension margin is placed against.
		void OnLeftMarginsChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
		{
			if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add || e.NewItems == null
				|| e.NewItems.OfType<FrameworkElement>().All(n => n.Tag is ExtensionTextViewMargin))
				return;
			TextArea area = textArea;
			// Not while the collection raises its event.
			area?.Dispatcher.BeginInvoke(new Action(() => {
				if (textArea == area)
					Reorder(area.LeftMargins);
			}));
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
				textArea.LeftMargins.CollectionChanged += OnLeftMarginsChanged;
			} else {
				host.AddMargin(Container, Element);
				if (Element.Parent is Panel panel)
					Reorder(new UIElementList(panel.Children));
			}
		}

		public void Detach()
		{
			if (textArea != null)
				textArea.LeftMargins.CollectionChanged -= OnLeftMarginsChanged;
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
