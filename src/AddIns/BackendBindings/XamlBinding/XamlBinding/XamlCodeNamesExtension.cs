using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.LanguageServices;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.XamlBinding
{
	/// <summary>
	/// Tells the C# and VB language service when an open XAML file, typed in or changed by its designer, names other elements
	/// than before: they are fields of its class, and the code behind would show an error for them until the next build.
	/// </summary>
	[OpenDevelop.Extensibility.Contribution]
	public sealed class XamlCodeNamesExtension : TextViewExtension
	{
		readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
		ITextEditor editor;
		string signature, sentFile;

		public override TextViewExtensionConfiguration TextViewExtensionConfiguration => new() {
			AppliesTo = [DocumentFilter.FromGlobPattern("**/*.xaml")],
		};

		public override void Attach(IServiceProvider textView)
		{
			if (textView is not ITextEditor view)
				return;
			editor = view;
			signature = XamlCodeNames.Parse(editor.Document.Text)?.Signature;
			timer.Tick += OnTick;
			editor.Document.TextChanged += OnTextChanged;
		}

		public override void Detach()
		{
			if (editor == null)
				return;
			timer.Stop();
			timer.Tick -= OnTick;
			editor.Document.TextChanged -= OnTextChanged;
			editor = null;
			// From now on the file on disk counts: the changes may have been given up.
			if (sentFile != null)
				Send(sentFile, "");
			sentFile = null;
		}

		void OnTextChanged(object sender, EventArgs e)
		{
			timer.Stop();
			timer.Start();
		}

		void OnTick(object sender, EventArgs e)
		{
			timer.Stop();
			if (editor?.FileName == null)
				return;
			var text = editor.Document.Text;
			// Not while it is no XML: the names before the typing stay.
			if (XamlCodeNames.Parse(text) is not { } names || names.Signature == signature)
				return;
			signature = names.Signature;
			sentFile = editor.FileName.ToString();
			Send(sentFile, text);
		}

		static async void Send(string fileName, string text)
		{
			// The code behind has the language of the project, and one service for both.
			var project = SD.ProjectService.FindProjectContainingFile(FileName.Create(fileName));
			var code = fileName + (string.Equals(project?.Language, "VB", StringComparison.OrdinalIgnoreCase) ? ".vb" : ".cs");
			if (project == null || SD.GetService<LanguageServiceRegistry>() is not { } registry || !registry.TryGetService(code, out var service))
				return;
			try {
				await service.UpsertDocumentAsync(new DocumentId(fileName), text, CancellationToken.None).ConfigureAwait(false);
				// Under a name that no editor has, so that the code behind itself asks again too.
				MessageBus.Send(service, new LanguageDocumentTextTakenMessageEventArgs(Path.ChangeExtension(code, ".g" + Path.GetExtension(code))));
			} catch (Exception ex) {
				LoggingService.Warn("The names of " + fileName + " did not reach the language service. " + ex.Message);
			}
		}
	}
}
