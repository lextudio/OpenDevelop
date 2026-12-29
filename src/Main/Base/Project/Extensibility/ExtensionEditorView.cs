using System;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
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
		public bool IsPreferredBindingForFile(FileName fileName) => Configuration(editorType).IsDefault;

		public bool CanCreateContentForFile(FileName fileName) => true;

		public double AutoDetectFileContent(FileName fileName, Stream fileContent, string detectedMimeType)
			=> Configuration(editorType).IsDefault ? 1 : 0.1; // the text editor claims what is text

		public IViewContent CreateContentForFile(OpenedFile file)
		{
			var configuration = Configuration(editorType);
			return new ExtensionEditorView(file, new ExtensionToolWindowPad(editorType, cancellationToken => createSession(editorType, cancellationToken)),
				configuration.Binary, configuration.ReadsFile, configuration.UsesStreams) { TabPageText = configuration.DisplayName };
		}

		// Secondary: the codon's fileNamePattern already chose the files; the views share the primary view's file.
		public bool ReattachWhenParserServiceIsReady => false;

		public bool CanAttachTo(IViewContent content) => content?.PrimaryFile != null;

		public IViewContent[] CreateSecondaryViewContent(IViewContent viewContent)
		{
			return new[] { CreateContentForFile(viewContent.PrimaryFile) };
		}

		static OpenDevelop.Extensibility.Documents.DocumentEditorConfiguration Configuration(Type editorType)
		{
			var editor = (OpenDevelop.Extensibility.Documents.DocumentEditor)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(editorType);
			return editor.DocumentEditorConfiguration;
		}
	}

	/// <summary>
	/// The WPF control of an in-process document editor that keeps the document in its own form
	/// (<c>DocumentEditorConfiguration.UsesStreams</c>); the editor returns it in a <see cref="WpfControlWrapper"/>. The
	/// members are called on the UI thread.
	/// </summary>
	public interface IDocumentStreamControl
	{
		/// <summary>
		/// Shows the document, also again after it changed outside the editor. When it throws, the IDE shows the error in
		/// place of the control and keeps the content until it can be loaded.
		/// </summary>
		void Load(string fileName, Stream stream);

		/// <summary>Writes the document: to disk, or to another view of the file the user switches to.</summary>
		void Save(string fileName, Stream stream);

		/// <summary>Raised when the user changed the document, which marks the file dirty.</summary>
		event EventHandler Changed;
	}

	/// <summary>
	/// A file open in an extension document editor. The IDE reads and writes the file; the content's data context (a
	/// <c>TextDocumentModel</c>, the extension's object in process or the IDE's mirror of it out of process) carries the
	/// file's path and text both ways. The file is dirty while the model's text differs from the text last loaded or
	/// saved. For a binary editor the text is the file's bytes in base64. An editor that reads its file itself gets the
	/// path only: the view is not registered on the file, so the IDE neither loads nor saves it (as a viewer of a large
	/// capture needs), and it closes when the file is deleted. An editor that uses streams has an
	/// <see cref="IDocumentStreamControl"/> in place of the model.
	/// </summary>
	public sealed class ExtensionEditorView : AbstractViewContent, IWholeFileView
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

		// For an editor that uses streams: its control, what it could not be given yet (the content is created
		// asynchronously, and a document may not load), and the place the control or its load error is shown in.
		readonly ContentPresenter streamHost;
		IDocumentStreamControl streamControl;
		byte[] unloaded;

		public ExtensionEditorView(OpenedFile file, ExtensionToolWindowPad content, bool binary = false, bool readsFile = false, bool usesStreams = false)
		{
			if (usesStreams)
				streamHost = new ContentPresenter();
			this.binary = binary;
			this.content = content ?? throw new ArgumentNullException(nameof(content));
			if (file == null)
				throw new ArgumentNullException(nameof(file));
			if (readsFile) {
				readFile = file;
				TabPageText = Path.GetFileName(file.FileName.ToString());
				TitleName = TabPageText;
				SD.FileService.FileRemoving += OnFileRemoving;
			} else {
				Files.Add(file);
			}
			content.RootChanged += delegate {
				Attach();
				SD.MainThread.InvokeAsyncAndForget(PublishContext);
			};
			if (content.Root != null)
				Attach();
		}

		public override object Control {
			get {
				if (streamHost == null)
					return content.Control;
				if (streamHost.Content == null)
					streamHost.Content = content.Control;
				return streamHost;
			}
		}

		public override object InitiallyFocusedControl => content.InitiallyFocusedControl;

		/// <summary>The extension's document editor class.</summary>
		public Type EditorType => content.ToolWindowType;

		/// <summary>A service of the view, else of the control an in-process editor wraps, or that control itself.</summary>
		public override object GetService(Type serviceType) => base.GetService(serviceType) ?? content.GetService(serviceType);

		/// <summary>Why the editor's control could not load the document, or null.</summary>
		public Exception LoadError { get; private set; }

		public override FileName PrimaryFileName => readFile?.FileName ?? base.PrimaryFileName;

		/// <summary>Whether the editor reads its file itself (the IDE gives it the path only).</summary>
		public bool ReadsFile => readFile != null;

		void OnFileRemoving(object sender, FileCancelEventArgs e)
		{
			if (FileUtility.IsEqualFileName(e.FileName, readFile.FileName) || FileUtility.IsBaseDirectory(e.FileName, readFile.FileName))
				WorkbenchWindow?.CloseWindow(true);
		}

		/// <summary>
		/// The content is created after the view was made active, and the Properties and Toolbox pads only ask a document for theirs when
		/// it becomes active. So they are told again once the content is there.
		/// </summary>
		void PublishContext()
		{
			var workbench = SD.Workbench;
			if (workbench?.ActiveViewContent != this)
				return;
			MessageBus.Send(workbench, new WorkbenchContextChangedEventArgs(workbench.ActiveWorkbenchWindow, this, workbench.ActiveContent,
				workbench.ActiveDockContent, WorkbenchContextChangeReason.ViewActivation, 0));
		}

		/// <summary>The renderer of the editor's content.</summary>
		public ExtensionToolWindowPad Content => content;

		/// <summary>The document's text as the IDE last saw it.</summary>
		public string Text => text;

		public override void Load(OpenedFile file, Stream stream)
		{
			if (streamHost != null) {
				var copy = new MemoryStream();
				stream.CopyTo(copy);
				unloaded = copy.ToArray();
				LoadStreamControl();
				return;
			}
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

		void LoadStreamControl()
		{
			if (streamControl == null || unloaded == null)
				return;
			try {
				loadingStream = true;
				streamControl.Load(PrimaryFileName?.ToString() ?? string.Empty, new MemoryStream(unloaded, writable: false));
				unloaded = null;
				LoadError = null;
				streamHost.Content = content.Control;
			} catch (Exception exception) {
				// The document may be broken, which is the user's to repair (in the text editor): what cannot be shown is kept,
				// so saving does not lose it.
				LoggingService.Warn("Extension document editor " + EditorType.FullName + " could not load " + PrimaryFileName, exception);
				LoadError = exception;
				streamHost.Content = new TextBox { IsReadOnly = true, TextWrapping = System.Windows.TextWrapping.Wrap, Text = exception.ToString() };
			} finally {
				loadingStream = false;
			}
		}

		bool loadingStream;

		void OnStreamControlChanged(object sender, EventArgs e)
		{
			if (!loadingStream && LoadError == null)
				PrimaryFile?.MakeDirty();
		}

		public override void Save(OpenedFile file, Stream stream)
		{
			if (streamHost != null) {
				if (unloaded != null)
					stream.Write(unloaded, 0, unloaded.Length);
				else
					streamControl?.Save(PrimaryFileName?.ToString() ?? string.Empty, stream);
				return;
			}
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
			if (streamHost != null) {
				if (streamControl != null)
					streamControl.Changed -= OnStreamControlChanged;
				streamControl = content.GetService(typeof(IDocumentStreamControl)) as IDocumentStreamControl;
				if (streamControl == null) {
					LoggingService.Warn("Extension document editor " + EditorType.FullName + ": its content is not a WpfControlWrapper of an IDocumentStreamControl.");
					return;
				}
				streamControl.Changed += OnStreamControlChanged;
				LoadStreamControl();
				return;
			}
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
				SD.FileService.FileRemoving -= OnFileRemoving;
			if (streamControl != null)
				streamControl.Changed -= OnStreamControlChanged;
			if (model != null)
				model.PropertyChanged -= OnModelChanged;
			content.Dispose();
			base.Dispose();
		}
	}
}
