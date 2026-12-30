// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using IProjectService = ICSharpCode.SharpDevelop.Project.IProjectService;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Workspaces;

namespace OpenDevelop.Terminal
{
	/// <summary>
	/// What the terminal needs of the IDE, through the new API: showing its window, opening a file at a position, and the
	/// open solution's directories, which it keeps current so that link detection can read them at once.
	/// </summary>
	static class TerminalWorkspace
	{
		static OpenDevelopExtensibility extensibility;
		static volatile string[] solutionDirectories = Array.Empty<string>();
		static readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>Completes when the main window is drawn and the IDE runs its startup commands.</summary>
		public static Task Started => started.Task;

		/// <summary>Called by the startup command.</summary>
		public static void SetStarted() => started.TrySetResult();

		/// <summary>The solution's directory first, then each project's; empty without a solution.</summary>
		public static IReadOnlyList<string> SolutionDirectories => solutionDirectories;

		/// <summary>Where a new terminal starts: the directory of the solution, also while it is still loading. Null without one.</summary>
		public static string StartDirectory {
			get {
				if (solutionDirectories.FirstOrDefault() is { } directory)
					return directory;
				var projects = SD.GetService<IProjectService>();
				string path = (projects?.LoadingSolution ?? projects?.CurrentSolution?.FileName)?.ToString();
				return path == null || Directory.Exists(path) ? path : Path.GetDirectoryName(path);
			}
		}

		/// <summary>Called once at startup.</summary>
		public static async Task InitializeAsync(OpenDevelopExtensibility value, CancellationToken cancellationToken)
		{
			extensibility = value;
			await value.Workspaces().SubscribeAsync(new SolutionListener(), cancellationToken);
			await RefreshAsync((await value.Workspaces().GetSolutionAsync(cancellationToken))?.Path, cancellationToken);
		}

		// Asks for the paths only: the snapshot of a whole solution has every file, and the IDE makes it on its UI thread.
		static async Task RefreshAsync(string solutionPath, CancellationToken cancellationToken)
		{
			solutionDirectories = string.IsNullOrEmpty(solutionPath) ? Array.Empty<string>()
				: (await extensibility.Workspaces().QueryProjectsAsync(projects => projects.Select(p => p.Path), cancellationToken)).Prepend(solutionPath).Select(Path.GetDirectoryName)
					.Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		}

		sealed class SolutionListener : ISolutionEventsListener
		{
			public Task OpenedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(e.SolutionPath, cancellationToken);
			public Task ClosedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(null, cancellationToken);
			public Task ProjectAddedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(e.SolutionPath, cancellationToken);
			public Task ProjectRemovedAsync(SolutionEventArgs e, CancellationToken cancellationToken) => RefreshAsync(e.SolutionPath, cancellationToken);
		}

		/// <summary>Shows the Terminal window; <paramref name="activate"/> gives it the keyboard.</summary>
		public static Task ShowAsync(bool activate = false)
			=> extensibility.Shell().ShowToolWindowAsync<TerminalPad>(activate, CancellationToken.None);

		/// <summary>Opens <paramref name="path"/> with the caret at <paramref name="line"/>, <paramref name="column"/> (both from 1).</summary>
		public static async Task OpenAtAsync(string path, int line, int column)
		{
			var documents = extensibility.Documents();
			// The open editor's text, else the file's: the position is counted in the text the user sees.
			string text = (await documents.GetOpenDocumentAsync(path, CancellationToken.None))?.Text ?? await File.ReadAllTextAsync(path);
			int offset = OffsetOf(text, line, column);
			await documents.OpenDocumentAsync(path, new OpenDocumentOptions(Selection: new(offset, 0), EnsureVisible: new(offset, 0)), CancellationToken.None);
		}

		/// <summary>The offset of 1-based <paramref name="line"/>, <paramref name="column"/>, clamped to the text and to the line.</summary>
		internal static int OffsetOf(string text, int line, int column)
		{
			int offset = 0;
			for (int current = 1; current < line; current++) {
				int next = text.IndexOf('\n', offset);
				if (next < 0)
					break;
				offset = next + 1;
			}
			int end = text.IndexOf('\n', offset);
			if (end < 0)
				end = text.Length;
			else if (end > offset && text[end - 1] == '\r')
				end--;
			return Math.Min(offset + Math.Max(0, column - 1), end);
		}
	}
}
