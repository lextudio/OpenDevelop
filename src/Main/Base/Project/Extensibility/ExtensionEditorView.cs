using System;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The display binding of an OpenDevelop.Extensibility <c>DocumentEditor</c> (installed through
	/// <see cref="DisplayBindingDescriptor.AddInTypeBindingCreator"/>): the files its codon matches open in an
	/// <see cref="ExtensionEditorView"/>, or, for a secondary editor, get one as a view beside their own editor.
	/// </summary>
	public sealed class ExtensionDisplayBinding : IDisplayBinding, ISecondaryDisplayBinding
	{
		readonly Type editorType;
		readonly Func<Type, CancellationToken, Task<ToolWindowSession>> createSession;

		public ExtensionDisplayBinding(Type editorType, Func<Type, CancellationToken, Task<ToolWindowSession>> createSession)
		{
			this.editorType = editorType ?? throw new ArgumentNullException(nameof(editorType));
			this.createSession = createSession ?? throw new ArgumentNullException(nameof(createSession));
		}

		/// <summary>Whether <paramref name="type"/> is an extension document editor.</summary>
		public static bool IsDocumentEditor(Type type)
			=> type != null && typeof(OpenDevelop.Extensibility.Documents.DocumentEditor).IsAssignableFrom(type) && !type.IsAbstract;

		// The codon's fileNamePattern already chose the files.
		public bool IsPreferredBindingForFile(FileName fileName) => true;

		public bool CanCreateContentForFile(FileName fileName) => true;

		public double AutoDetectFileContent(FileName fileName, Stream fileContent, string detectedMimeType) => 1;

		public IViewContent CreateContentForFile(OpenedFile file)
		{
			var configuration = Configuration(editorType);
			return new ExtensionEditorView(file, new ExtensionToolWindowPad(editorType, cancellationToken => createSession(editorType, cancellationToken)),
				configuration.Binary, configuration.ReadsFile);
		}

		// Secondary: the codon's fileNamePattern already chose the files; the views share the primary view's file.
		public bool ReattachWhenParserServiceIsReady => false;

		public bool CanAttachTo(IViewContent content) => content?.PrimaryFile != null;

		public IViewContent[] CreateSecondaryViewContent(IViewContent viewContent)
		{
			var view = (ExtensionEditorView)CreateContentForFile(viewContent.PrimaryFile);
			view.TabPageText = DisplayName(editorType);
			return new IViewContent[] { view };
		}

		static string DisplayName(Type editorType)
			=> Configuration(editorType).DisplayName;

		static OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration Configuration(Type editorType)
		{
			var editor = (OpenDevelop.Extensibility.Documents.DocumentEditor)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(editorType);
			return editor.DocumentEditorConfiguration;
		}
	}

	/// <summary>
	/// A file open in an extension document editor. The IDE reads and writes the file; the content's data context (a
	/// <c>TextDocumentModel</c>, the extension's object in process or the IDE's mirror of it out of process) carries the
	/// file's path and text both ways. The file is dirty while the model's text differs from the text last loaded or
	/// saved. For a binary editor the text is the file's bytes in base64. An editor that reads its file itself gets the
	/// path only: the view is not registered on the file, so the IDE neither loads nor saves it (as a viewer of a large
	/// capture needs), and it closes when the file is deleted.
	/// </summary>
	public sealed class ExtensionEditorView : AbstractViewContent
	{
		const string FilePathProperty = "FilePath", TextProperty = "Text", SaveStampProperty = "SaveStamp";
		int saves;

		readonly ExtensionToolWindowPad content;
		INotifyPropertyChanged model;
		string savedText = string.Empty;
		string text = string.Empty;
		Encoding encoding = new UTF8Encoding(false);
		readonly bool binary;
		readonly OpenedFile readFile;

		public ExtensionEditorView(OpenedFile file, ExtensionToolWindowPad content, bool binary = false, bool readsFile = false)
		{
			this.binary = binary;
			this.content = content ?? throw new ArgumentNullException(nameof(content));
			if (file == null)
				throw new ArgumentNullException(nameof(file));
			if (readsFile) {
				readFile = file;
				TabPageText = Path.GetFileName(file.FileName.ToString());
				TitleName = TabPageText;
				FileService.FileRemoving += OnFileRemoving;
			} else {
				Files.Add(file);
			}
			content.RootChanged += delegate { Attach(); };
			if (content.Root != null)
				Attach();
		}

		public override object Control => content.Control;

		public override FileName PrimaryFileName => readFile?.FileName ?? base.PrimaryFileName;

		/// <summary>Whether the editor reads its file itself (the IDE gives it the path only).</summary>
		public bool ReadsFile => readFile != null;

		void OnFileRemoving(object sender, FileCancelEventArgs e)
		{
			if (FileUtility.IsEqualFileName(e.FileName, readFile.FileName) || FileUtility.IsBaseDirectory(e.FileName, readFile.FileName))
				WorkbenchWindow?.CloseWindow(true);
		}

		/// <summary>The renderer of the editor's content.</summary>
		public ExtensionToolWindowPad Content => content;

		/// <summary>The document's text as the IDE last saw it.</summary>
		public string Text => text;

		public override void Load(OpenedFile file, Stream stream)
		{
			if (binary) {
				var buffer = new MemoryStream();
				stream.CopyTo(buffer);
				text = Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
				savedText = text;
				Push();
				return;
			}
			using (var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true)) {
				text = reader.ReadToEnd();
				encoding = reader.CurrentEncoding;
			}
			savedText = text;
			Push();
		}

		public override void Save(OpenedFile file, Stream stream)
		{
			if (binary) {
				byte[] content = Convert.FromBase64String(text);
				stream.Write(content, 0, content.Length);
			} else {
				byte[] bytes = encoding.GetPreamble();
				stream.Write(bytes, 0, bytes.Length);
				bytes = encoding.GetBytes(text);
				stream.Write(bytes, 0, bytes.Length);
			}
			savedText = text;
			// Optional: an editor whose model has no SaveStamp is not told.
			if (model != null && TypeDescriptor.GetProperties(model)[SaveStampProperty] != null)
				Set(SaveStampProperty, (++saves).ToString(System.Globalization.CultureInfo.InvariantCulture));
		}

		protected override void OnFileNameChanged(OpenedFile file)
		{
			base.OnFileNameChanged(file);
			Push();
		}

		// A new rendering (the first, or after the extension's process restarted) gets the IDE's path and text.
		void Attach()
		{
			if (model != null)
				model.PropertyChanged -= OnModelChanged;
			model = content.Root?.DataContext as INotifyPropertyChanged;
			if (model == null) {
				LoggingService.Warn("Extension document editor " + content.ToolWindowType.FullName + ": its data context is not a TextDocumentModel.");
				return;
			}
			model.PropertyChanged += OnModelChanged;
			Push();
		}

		void Push()
		{
			if (model == null)
				return;
			Set(FilePathProperty, PrimaryFileName?.ToString() ?? string.Empty);
			Set(TextProperty, text);
		}

		void Set(string name, string value)
		{
			PropertyDescriptor property = TypeDescriptor.GetProperties(model)[name];
			if (property == null || property.IsReadOnly) {
				LoggingService.Warn("Extension document editor " + content.ToolWindowType.FullName + " has no writable " + name + ".");
				return;
			}
			if (!Equals(property.GetValue(model), value))
				property.SetValue(model, value);
		}

		void OnModelChanged(object sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName != TextProperty)
				return;
			string changed = TypeDescriptor.GetProperties(model)[TextProperty]?.GetValue(model) as string ?? string.Empty;
			SD.MainThread.InvokeIfRequired(() => {
				if (changed == text)
					return;
				text = changed;
				if (PrimaryFile != null && text != savedText)
					PrimaryFile.MakeDirty();
			});
		}

		public override void Dispose()
		{
			if (readFile != null)
				FileService.FileRemoving -= OnFileRemoving;
			if (model != null)
				model.PropertyChanged -= OnModelChanged;
			content.Dispose();
			base.Dispose();
		}
	}
}
