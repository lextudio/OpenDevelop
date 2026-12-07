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

	/// <summary>One entry of a file dialog's type list, as VisualStudio.Extensibility's DialogFilter: a name and its extensions.</summary>
	public sealed class DialogFilter
	{
		/// <param name="name">The text the list shows (<c>C# files</c>).</param>
		/// <param name="extensions">Extensions with or without the dot or a wildcard: <c>.cs</c>, <c>cs</c> and <c>*.cs</c> are the same.</param>
		public DialogFilter(string name, params string[] extensions)
		{
			if (string.IsNullOrWhiteSpace(name) || name.Contains('|'))
				throw new ArgumentException("A filter needs a name without '|'.", nameof(name));
			if (extensions == null || extensions.Length == 0)
				throw new ArgumentException("A filter needs at least one extension.", nameof(extensions));
			var patterns = new List<string>(extensions.Length);
			foreach (string extension in extensions) {
				string trimmed = extension?.Trim() ?? "";
				if (trimmed.StartsWith("*.", StringComparison.Ordinal))
					trimmed = trimmed.Substring(2);
				else if (trimmed.StartsWith(".", StringComparison.Ordinal))
					trimmed = trimmed.Substring(1);
				if (trimmed.Length == 0 || trimmed.IndexOfAny(new[] { '|', ';', '/', '\\' }) >= 0)
					throw new ArgumentException("Not a file extension: " + extension, nameof(extensions));
				patterns.Add("*." + trimmed);
			}
			Name = name;
			Extensions = patterns;
		}

		public string Name { get; }

		/// <summary>The extensions as wildcard patterns (<c>*.cs</c>); <c>*.*</c> for every file.</summary>
		public IReadOnlyList<string> Extensions { get; }
	}

	/// <summary>The type list of a file dialog, as VisualStudio.Extensibility's DialogFilters.</summary>
	public sealed class DialogFilters
	{
		public DialogFilters(params DialogFilter[] filters)
		{
			if (filters == null || filters.Length == 0)
				throw new ArgumentException("At least one filter is required.", nameof(filters));
			foreach (DialogFilter filter in filters)
				ArgumentNullException.ThrowIfNull(filter, nameof(filters));
			Filters = filters;
		}

		public IReadOnlyList<DialogFilter> Filters { get; }

		/// <summary>The filter selected when the dialog opens (0-based).</summary>
		public int DefaultFilterIndex { get; init; }
	}

	/// <summary>What an open or save dialog starts with, as VisualStudio.Extensibility's FileDialogOptions; every part is optional.</summary>
	public sealed class FileDialogOptions
	{
		public string? Title { get; init; }

		public string? InitialDirectory { get; init; }

		/// <summary>The file name the dialog proposes.</summary>
		public string? InitialFileName { get; init; }

		/// <summary>The type list; every file when null.</summary>
		public DialogFilters? Filters { get; init; }
	}

	/// <summary>What a folder dialog starts with, as VisualStudio.Extensibility's FolderDialogOptions.</summary>
	public sealed class FolderDialogOptions
	{
		public string? Title { get; init; }

		public string? InitialDirectory { get; init; }
	}

	/// <summary>How background work reports progress, as VisualStudio.Extensibility's ProgressReporterOptions.</summary>
	public sealed class ProgressReporterOptions
	{
		/// <param name="isWorkCancellable">Whether the user may cancel the work; see <see cref="ProgressReporter.CancellationToken"/>.</param>
		public ProgressReporterOptions(bool isWorkCancellable = false)
		{
			IsWorkCancellable = isWorkCancellable;
		}

		public bool IsWorkCancellable { get; }
	}

	/// <summary>One progress update, as VisualStudio.Extensibility's ProgressStatus.</summary>
	public sealed class ProgressStatus
	{
		/// <param name="percentComplete">0 to 100, or null when the amount done is unknown.</param>
		/// <param name="description">What the work is doing now; optional.</param>
		public ProgressStatus(int? percentComplete, string? description = null)
		{
			if (percentComplete is < 0 or > 100)
				throw new ArgumentOutOfRangeException(nameof(percentComplete), "A percentage is between 0 and 100.");
			PercentComplete = percentComplete;
			Description = description;
		}

		public int? PercentComplete { get; }

		public string? Description { get; }
	}

	/// <summary>
	/// The IDE's progress entry for one piece of background work (its status bar), as VisualStudio.Extensibility's
	/// ProgressReporter. Dispose it when the work ends. May be used from any thread.
	/// </summary>
	public sealed class ProgressReporter : IProgress<ProgressStatus>, IDisposable
	{
		readonly CancellationTokenSource canceled = new();
		Hosting.IProgressSink? sink;

		internal ProgressReporter()
		{
		}

		internal void Attach(Hosting.IProgressSink progressSink) => sink = progressSink;

		/// <summary>Canceled when the user cancels the work (only for cancellable work); the work should then stop.</summary>
		public CancellationToken CancellationToken => canceled.Token;

		internal void Cancel()
		{
			try {
				canceled.Cancel();
			} catch (ObjectDisposedException) {
			}
		}

		public void Report(ProgressStatus value)
		{
			ArgumentNullException.ThrowIfNull(value);
			Volatile.Read(ref sink)?.Report(value.PercentComplete, value.Description);
		}

		/// <summary>Ends the IDE's progress entry; later reports are ignored.</summary>
		public void Dispose() => Interlocked.Exchange(ref sink, null)?.Dispose();
	}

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

		/// <summary>Asks the user for an existing file; null when they cancel. Mirrors VisualStudio.Extensibility's ShowOpenFileDialogAsync.</summary>
		public Task<string?> ShowOpenFileDialogAsync(FileDialogOptions options, CancellationToken cancellationToken)
			=> First(ShowFileDialogAsync(Hosting.FileDialogKind.Open, options, cancellationToken));

		/// <summary>Asks the user for one or more existing files; null when they cancel.</summary>
		public Task<IReadOnlyList<string>?> ShowOpenMultipleFilesDialogAsync(FileDialogOptions options, CancellationToken cancellationToken)
			=> ShowFileDialogAsync(Hosting.FileDialogKind.OpenMultiple, options, cancellationToken);

		/// <summary>Asks the user where to save a file (confirming an overwrite); null when they cancel.</summary>
		public Task<string?> ShowSaveAsFileDialogAsync(FileDialogOptions options, CancellationToken cancellationToken)
			=> First(ShowFileDialogAsync(Hosting.FileDialogKind.Save, options, cancellationToken));

		/// <summary>Asks the user for a folder; null when they cancel. Mirrors VisualStudio.Extensibility's ShowOpenFolderDialogAsync.</summary>
		public Task<string?> ShowOpenFolderDialogAsync(FolderDialogOptions options, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(options);
			return ShowFolderPickerAsync(options.Title ?? "", options.InitialDirectory, cancellationToken);
		}

		// Validates synchronously, as the other members do; only the dialog itself is awaited.
		Task<IReadOnlyList<string>?> ShowFileDialogAsync(Hosting.FileDialogKind kind, FileDialogOptions options, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(options);
			var request = Hosting.FileDialogRequest.Create(kind, options);
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowFileDialogAsync(request, cancellationToken);
		}

		static async Task<string?> First(Task<IReadOnlyList<string>?> files)
			=> await files.ConfigureAwait(false) is { Count: > 0 } chosen ? chosen[0] : null;

		/// <summary>
		/// Starts the IDE's progress entry for background work named <paramref name="workDisplayName"/>; it is not
		/// cancellable by the user. Mirrors VisualStudio.Extensibility's StartProgressReportingAsync.
		/// </summary>
		public Task<ProgressReporter> StartProgressReportingAsync(string workDisplayName, CancellationToken cancellationToken)
			=> StartProgressReportingAsync(workDisplayName, new ProgressReporterOptions(), cancellationToken);

		/// <summary>Starts the IDE's progress entry for background work, with <paramref name="options"/>.</summary>
		public Task<ProgressReporter> StartProgressReportingAsync(string workDisplayName, ProgressReporterOptions options, CancellationToken cancellationToken)
		{
			if (string.IsNullOrWhiteSpace(workDisplayName))
				throw new ArgumentException("The work needs a display name.", nameof(workDisplayName));
			ArgumentNullException.ThrowIfNull(options);
			cancellationToken.ThrowIfCancellationRequested();
			return StartAsync(workDisplayName, options, cancellationToken);
		}

		async Task<ProgressReporter> StartAsync(string workDisplayName, ProgressReporterOptions options, CancellationToken cancellationToken)
		{
			var reporter = new ProgressReporter();
			Hosting.IProgressSink sink = await extensibility.Host.StartProgressAsync(workDisplayName, options.IsWorkCancellable, reporter.Cancel, cancellationToken).ConfigureAwait(false);
			reporter.Attach(sink);
			return reporter;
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
