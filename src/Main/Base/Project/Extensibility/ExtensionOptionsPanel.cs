using System;
using System.ComponentModel;
using System.Globalization;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// A Tools &gt; Options page of an OpenDevelop.Extensibility <c>OptionsPage</c> (an <c>OptionPanel</c> codon with
	/// <c>extensionOptionsPage</c>): its content is rendered like an extension tool window's, created each time the
	/// dialog shows the page, and accepting the dialog sets the <c>OptionsPageModel</c>'s <c>SaveStamp</c>.
	/// </summary>
	public sealed class ExtensionOptionsPanel : IOptionPanel, IDisposable
	{
		const string SaveStampProperty = "SaveStamp";
		static int saves;

		readonly ExtensionToolWindowPad content;

		public ExtensionOptionsPanel(Type optionsPageType)
		{
			if (optionsPageType == null)
				throw new ArgumentNullException(nameof(optionsPageType));
			var factory = ExtensionDocumentView.SessionFactory ?? throw new InvalidOperationException("No extension tool window session factory is installed.");
			content = new ExtensionToolWindowPad(optionsPageType, cancellationToken => factory(optionsPageType, cancellationToken));
		}

		/// <summary>The renderer of the page's content.</summary>
		public ExtensionToolWindowPad Content => content;

		public object Owner { get; set; }

		public object Control => content.Control;

		// The page loads its options when its content is created.
		public void LoadOptions()
		{
		}

		public bool SaveOptions()
		{
			object model = content.Root?.DataContext;
			if (model == null) {
				// Never rendered (the dialog was accepted before the page finished loading): nothing was changed.
				return true;
			}
			PropertyDescriptor stamp = TypeDescriptor.GetProperties(model)[SaveStampProperty];
			if (stamp == null || stamp.IsReadOnly) {
				LoggingService.Warn("Extension options page " + content.ToolWindowType.FullName + ": its data context is not an OptionsPageModel.");
				return true;
			}
			stamp.SetValue(model, (++saves).ToString(CultureInfo.InvariantCulture));
			return true;
		}

		public void Dispose() => content.Dispose();
	}
}
