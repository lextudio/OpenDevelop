using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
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
