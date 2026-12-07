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
			switch (Container) {
				case TextViewMarginContainer.Left:
					textArea.LeftMargins.Add(Element);
					break;
				case TextViewMarginContainer.Right:
				case TextViewMarginContainer.Top:
				case TextViewMarginContainer.Bottom:
				case TextViewMarginContainer.BottomRightCorner:
					host.AddMargin(Container, Element);
					break;
				default:
					throw new ArgumentOutOfRangeException(nameof(Container), Container, null);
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
}
