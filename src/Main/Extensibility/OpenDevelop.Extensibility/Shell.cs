using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Shell
{
	/// <summary>The buttons of a prompt.</summary>
	public enum PromptOptions
	{
		/// <summary>An OK button; the result is always <c>true</c>.</summary>
		OK,
		/// <summary>OK and Cancel; the result is <c>true</c> for OK.</summary>
		OKCancel,
	}

	/// <summary>The buttons of a dialog.</summary>
	public enum DialogOption
	{
		/// <summary>A Close button; the result is <see cref="DialogResult.None"/>.</summary>
		Close,
		/// <summary>OK and Cancel; closing the window counts as Cancel.</summary>
		OKCancel,
	}

	/// <summary>How the user closed a dialog.</summary>
	public enum DialogResult
	{
		None,
		OK,
		Cancel,
	}

	/// <summary>IDE commands an extension can run, each as its menu item does.</summary>
	public enum IdeCommand
	{
		/// <summary>File &gt; Open &gt; Solution: asks the user for a solution and opens it.</summary>
		OpenSolution,
		/// <summary>File &gt; New &gt; Solution: the new-solution dialog.</summary>
		NewSolution,
	}

	/// <summary>
	/// A program to start in the IDE's integrated terminal: its arguments, working directory, the tab's title, and a
	/// stable key the IDE uses to reuse the same terminal (distinct from the title).
	/// </summary>
	public sealed record TerminalRequest(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, string? Title = null, string? SessionKey = null);

	/// <summary>The IDE's name, version (as About shows it) and copyright notice.</summary>
	public sealed record ProductInfo(string Name, string Version, string Copyright);

	/// <summary>The shell area: prompts and other IDE-wide UI.</summary>
	public sealed class ShellExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal ShellExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>Shows a modal prompt owned by the IDE and returns whether the user accepted it.</summary>
		public Task<bool> ShowPromptAsync(string message, PromptOptions options, CancellationToken cancellationToken)
		{
			if (message == null)
				throw new ArgumentNullException(nameof(message));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowPromptAsync(message, options, cancellationToken);
		}

		/// <summary>
		/// Shows a modal dialog owned by the IDE whose body is <paramref name="content"/> (rendered and bound like a tool
		/// window's, in or out of process) and returns how the user closed it. The caller keeps ownership of the content.
		/// Cancelling the token closes the dialog.
		/// </summary>
		public Task<DialogResult> ShowDialogAsync(ToolWindows.RemoteUserControl content, string title, DialogOption options, CancellationToken cancellationToken)
		{
			if (content == null)
				throw new ArgumentNullException(nameof(content));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowDialogAsync(content.DataContext, content.Xaml, title ?? "", options, cancellationToken);
		}

		/// <summary>Runs an IDE command as its menu item does; completes when the command (and any dialog it shows) is done.</summary>
		public Task ExecuteCommandAsync(IdeCommand command, CancellationToken cancellationToken)
		{
			if (!Enum.IsDefined(command))
				throw new ArgumentOutOfRangeException(nameof(command));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ExecuteIdeCommandAsync(command, cancellationToken);
		}

		/// <summary>
		/// Closes the extension tool window whose type has this full name, if it is open in the document area
		/// (<c>ToolWindowPlacement.Document</c>). A pad cannot be closed this way: <see cref="NotSupportedException"/>.
		/// </summary>
		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(toolWindowType))
				throw new ArgumentException("A tool window type name is required.", nameof(toolWindowType));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.CloseToolWindowAsync(toolWindowType, cancellationToken);
		}

		/// <summary>Puts <paramref name="text"/> on the system clipboard.</summary>
		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(text);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.SetClipboardTextAsync(text, cancellationToken);
		}

		/// <summary>
		/// Shows the Terminal pad and starts <paramref name="request"/>'s program in it.
		/// <see cref="InvalidOperationException"/> when the IDE has no integrated terminal.
		/// </summary>
		public Task OpenTerminalAsync(TerminalRequest request, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(request);
			if (string.IsNullOrEmpty(request.Executable))
				throw new ArgumentException("An executable is required.", nameof(request));
			if (string.IsNullOrEmpty(request.WorkingDirectory) || !System.IO.Path.IsPathFullyQualified(request.WorkingDirectory))
				throw new ArgumentException("The working directory must be fully qualified: " + request.WorkingDirectory, nameof(request));
			ArgumentNullException.ThrowIfNull(request.Arguments);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.OpenTerminalAsync(request, cancellationToken);
		}

		/// <summary>Asks the user for a folder; null when they cancel. <paramref name="initialDirectory"/> is optional.</summary>
		public Task<string?> ShowFolderPickerAsync(string title, string? initialDirectory, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(title);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowFolderPickerAsync(title, initialDirectory, cancellationToken);
		}

		/// <summary>The IDE's name, version and copyright notice, for an extension that shows them (a start page, an About box).</summary>
		public Task<ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.GetProductInfoAsync(cancellationToken);
		}

		/// <summary>Shows the extension tool window whose type has this full name (see <c>ShowToolWindowAsync&lt;T&gt;</c>).</summary>
		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(toolWindowType))
				throw new ArgumentException("A tool window type name is required.", nameof(toolWindowType));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowToolWindowAsync(toolWindowType, activate, cancellationToken);
		}
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Shell;

	public static class ShellExtensibilityExtensions
	{
		/// <summary>The shell area of the IDE API.</summary>
		public static ShellExtensibility Shell(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new ShellExtensibility(extensibility);
		}
	}
}
