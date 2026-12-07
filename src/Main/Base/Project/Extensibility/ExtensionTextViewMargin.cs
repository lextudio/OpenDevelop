using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// An extension's text view margin (<see cref="TextViewMarginProvider"/>) in one editor: attached, it renders the
	/// provider's content like a tool window's in the editor's margin container; detached, it removes and disposes it.
	/// </summary>
	public sealed class ExtensionTextViewMargin : ITextEditorExtension
	{
		/// <summary>Creates a margin's session; installed at startup next to the tool window one.</summary>
		public static Func<Type, TextViewMarginTarget, CancellationToken, Task<ToolWindowSession>> SessionFactory { get; set; }

		TextArea textArea;
		ExtensionToolWindowPad content;

		public ExtensionTextViewMargin(Type providerType, TextViewMarginContainer container)
		{
			ProviderType = providerType ?? throw new ArgumentNullException(nameof(providerType));
			Container = container;
		}

		public Type ProviderType { get; }

		public TextViewMarginContainer Container { get; }

		/// <summary>The rendered margin while attached.</summary>
		public FrameworkElement Element { get; private set; }

		public void Attach(ITextEditor editor)
		{
			var factory = SessionFactory ?? throw new InvalidOperationException("No extension text view margin session factory is installed.");
			textArea = editor.GetService(typeof(TextArea)) as TextArea;
			if (textArea == null)
				return; // not an AvalonEdit editor: no margin container
			var target = new TextViewMarginTarget(editor.FileName?.ToString());
			content = new ExtensionToolWindowPad(ProviderType, cancellationToken => factory(ProviderType, target, cancellationToken));
			Element = (FrameworkElement)content.Control;
			Element.Tag = this;
			switch (Container) {
				case TextViewMarginContainer.Left:
					textArea.LeftMargins.Add(Element);
					break;
				default:
					throw new ArgumentOutOfRangeException(nameof(Container), Container, null);
			}
		}

		public void Detach()
		{
			if (Element != null)
				textArea?.LeftMargins.Remove(Element);
			content?.Dispose();
			content = null;
			Element = null;
			textArea = null;
		}
	}
}
