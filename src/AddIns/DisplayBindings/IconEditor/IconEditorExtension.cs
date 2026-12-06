using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.IconEditor
{
	[Contribution]
	public sealed class IconEditorExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.IconEditor", new Version(1, 0), "Daniel Grunwald", "Icon Editor", "Allows editing .ico files."),
			// The editor is a WPF control of this assembly, rendered in the IDE's process.
			RequiresInProcessHosting = true,
		};

		/// <summary>.ico in the file dialogs.</summary>
		[Contribution]
		public static FileType Icons { get; } = new("ICSharpCode.IconEditor.Icons", "Icon Files", ".ico") {
			MimeType = "image/x-icon",
		};
	}

	/// <summary>Opens .ico and .cur files: one image per size and colour depth, each importable and exportable.</summary>
	[Contribution]
	public sealed class IconDocumentEditor : DocumentEditor
	{
		public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Icon Editor", ".ico", ".cur") {
			Binary = true,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> Task.FromResult(new RemoteUserControl(new BinaryDocumentModel(), Xaml));

		internal const string Xaml = """
			<ie:EditorPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			                xmlns:ie="clr-namespace:ICSharpCode.IconEditor;assembly=ICSharpCode.IconEditor" />
			""";
	}

	partial class EditorPanel
	{
		BinaryDocumentModel model;
		string shownText;

		// The panel shows the model's bytes, and puts the icon back into the model when it is edited.
		void AttachModel()
		{
			DataContextChanged += (sender, e) => {
				if (model != null)
					model.PropertyChanged -= OnModelChanged;
				model = e.NewValue as BinaryDocumentModel;
				if (model != null) {
					model.PropertyChanged += OnModelChanged;
					ShowModel();
				}
			};
			IconWasEdited += delegate {
				if (model == null)
					return;
				var stream = new MemoryStream();
				SaveIcon(stream);
				byte[] bytes = stream.ToArray();
				shownText = Convert.ToBase64String(bytes);
				model.SetBytes(bytes);
			};
		}

		void OnModelChanged(object sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(TextDocumentModel.Text))
				Dispatcher.InvokeAsync(ShowModel);
		}

		void ShowModel()
		{
			if (model == null || model.Text == shownText)
				return;
			shownText = model.Text;
			byte[] bytes = model.GetBytes();
			try {
				ShowFile(bytes.Length == 0 ? new IconFile() : new IconFile(new MemoryStream(bytes, false)));
				errorText.Visibility = Visibility.Collapsed;
			} catch (Exception ex) when (ex is InvalidIconException or EndOfStreamException or ArgumentException) {
				ShowFile(new IconFile());
				errorText.Text = ex.Message;
				errorText.Visibility = Visibility.Visible;
			}
		}
	}
}
