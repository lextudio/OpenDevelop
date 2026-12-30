#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
	/// <summary>
	/// Shows what language servers say: messages and progress in the status bar, which do not interrupt typing, and a dialog
	/// only for a question. A question about a document to open outside the IDE goes to the browser.
	/// </summary>
	sealed class LspUserInterface : ILspUserInterface
	{
		public void ShowMessage(string languageId, string message, bool isProblem)
			=> SD.MainThread.InvokeAsyncAndForget(() => SD.StatusBar.SetMessage(languageId + ": " + message.ReplaceLineEndings(" "), highlighted: isProblem));

		/// <summary>The number of the chosen action. Cancel, which the server does not offer, answers with none of them.</summary>
		public Task<int> ChooseAsync(string languageId, string message, IReadOnlyList<string> actions)
			=> SD.MainThread.InvokeAsync(() => SD.MessageService.ShowCustomDialogAsync(languageId, message, 0, actions.Count, [.. actions, "${res:Global.CancelButtonText}"])).Unwrap();

		public Task<bool> ShowDocumentAsync(string fileNameOrUri, bool external, TextPosition? position)
			=> SD.MainThread.InvokeAsync(() => Open(fileNameOrUri, external, position));

		/// <summary>Opens a file in the editor, or a web page in the browser. Nothing else: the address comes from a server.</summary>
		internal static bool Open(string fileNameOrUri, bool external, TextPosition? position)
		{
			try {
				if (Uri.TryCreate(fileNameOrUri, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") {
					ShellOpener.Current.OpenLink(uri.AbsoluteUri);
					return true;
				}
				if (external || !File.Exists(fileNameOrUri))
					return false;
				var fileName = FileName.Create(fileNameOrUri);
				return (position is { } at ? SD.FileService.JumpToFilePosition(fileName, at.Line, at.Column) : SD.FileService.OpenFile(fileName)) != null;
			} catch (Exception ex) {
				LoggingService.Warn("Opening '" + fileNameOrUri + "' for a language server failed. " + ex.Message);
				return false;
			}
		}

		public ILspProgress BeginProgress(string title) => new Progress(title);

		sealed class Progress : ILspProgress
		{
			readonly string title;
			IProgressMonitor? monitor;
			bool ended;

			public Progress(string title)
			{
				this.title = title;
				SD.MainThread.InvokeAsyncAndForget(() => {
					if (ended)
						return;
					monitor = SD.StatusBar.CreateProgressMonitor();
					monitor.TaskName = title;
				});
			}

			public void Report(string? message, double? fraction) => SD.MainThread.InvokeAsyncAndForget(() => {
				if (monitor == null)
					return;
				if (!string.IsNullOrEmpty(message))
					monitor.TaskName = title + ": " + message;
				if (fraction is { } value)
					monitor.Progress = Math.Clamp(value, 0, 1);
			});

			public void Dispose() => SD.MainThread.InvokeAsyncAndForget(() => {
				ended = true;
				monitor?.Dispose();
				monitor = null;
			});
		}
	}
}
