using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;
using Microsoft.VisualStudio.Threading;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>The in-process implementation of the OpenDevelop.Extensibility API over the <see cref="SD"/> services.</summary>
	public sealed class SDExtensibilityHost : IExtensibilityHost
	{
		public async Task<bool> ShowPromptAsync(string message, PromptOptions options, CancellationToken cancellationToken)
		{
			switch (options) {
				case PromptOptions.OK:
					await SD.MainThread.InvokeAsync(() => SD.MessageService.ShowMessage(message), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).ConfigureAwait(false);
					return true;
				case PromptOptions.OKCancel:
					int button = await SD.MessageService.ShowCustomDialogAsync(SD.MessageService.DefaultMessageBoxTitle, message, 0, 1, "OK", "Cancel").ConfigureAwait(false);
					return button == 0;
				default:
					throw new ArgumentOutOfRangeException(nameof(options), options, null);
			}
		}

		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync(() => { SD.FileService.OpenFile(FileName.Create(path)); }, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public async Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken)
		{
			var content = await SD.FileService.GetFileContentAsync(FileName.Create(path), cancellationToken).ConfigureAwait(false);
			return content.Text;
		}

		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken)
		{
			return SD.MainThread.InvokeAsync<IReadOnlyList<string>>(
				() => SD.FileService.OpenedFiles.Where(f => !f.IsUntitled).Select(f => f.FileName.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
				System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
		}

		public async Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken)
		{
			// The pad is created on the main thread; its categories are thread-safe afterwards.
			IOutputCategory category = await SD.MainThread.InvokeAsync(() => SD.OutputPad.GetOrCreateCategory(displayName), System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).ConfigureAwait(false);
			return new OutputCategorySink(category);
		}

		sealed class OutputCategorySink : IOutputChannelSink
		{
			readonly IOutputCategory category;

			public OutputCategorySink(IOutputCategory category)
			{
				this.category = category;
			}

			public void Write(string text) => category.AppendText(text);
		}

		/// <summary>
		/// Creates the factory the IDE installs as <see cref="CommandWrapper.AddInTypeCommandCreator"/>: commands run as
		/// joinable tasks on the thread pool, and their exceptions are shown to the user.
		/// </summary>
		public static ExtensionCommandFactory CreateCommandFactory()
		{
			return new ExtensionCommandFactory(
				new SDExtensibilityHost(),
				() => new ClientContext(SD.Workbench?.ActiveViewContent?.PrimaryFileName),
				work => SD.JoinableTaskFactory.RunAsync(async () => {
					await TaskScheduler.Default;
					await work();
				}).Task,
				ex => SD.MessageService.ShowException(ex));
		}

		/// <summary>The context captured on the UI thread when the command was invoked.</summary>
		sealed class ClientContext : IClientContext
		{
			readonly string activeDocumentPath;

			public ClientContext(FileName activeDocument)
			{
				activeDocumentPath = activeDocument?.ToString();
			}

			public Task<string> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(activeDocumentPath);
		}
	}
}
