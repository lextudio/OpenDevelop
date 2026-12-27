// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.GitAddIn
{
	/// <summary>The Git status badges of the Solution Explorer, through the new API's item badges.</summary>
	public static class OverlayIconManager
	{
		public static readonly IItemBadgeProvider Provider = new GitBadgeProvider();

		static ItemBadgeRegistration registration;

		static OverlayIconManager() => GitStatusService.StatusChanged += () => registration?.Invalidate(null);

		/// <summary>Set once at startup by <see cref="StartGitCommand"/>.</summary>
		public static ItemBadgeRegistration Registration {
			set => registration = value;
		}

		public static void Invalidate(string fileName)
		{
			GitStatusService.ClearCachedStatus(fileName);
			registration?.Invalidate(fileName);
		}

		/// <summary>The status of any file of the repository may have changed.</summary>
		public static void Refresh(string repository)
		{
			GitStatusService.ClearCachedStatus(repository);
			registration?.Invalidate(null);
		}

		sealed class GitBadgeProvider : IItemBadgeProvider
		{
			public ItemBadge GetBadge(string path, bool isDirectory)
				=> OverlayIconManager.GetBadge(GitStatusService.GetStatusForTreeNode(path, isDirectory));
		}

		// Only genuinely non-clean states get a badge - a clean tracked file shows nothing, matching
		// VS/VS Code convention (GitStatusService doesn't distinguish "clean and tracked" from "not in a git repo at all" -
		// both report GitFileStatus.None).
		public static ItemBadge GetBadge(GitFileStatus status)
		{
			GitStatusPresentation presentation = GitStatusPresentationService.GetPresentation(status);
			return presentation.HasOverlay ? new ItemBadge(presentation.Key, Glyph(presentation.Glyph), presentation.ColorHex) : null;
		}

		static string Glyph(string glyph) => glyph switch {
			"+" => "M7,3 L9,3 L9,7 L13,7 L13,9 L9,9 L9,13 L7,13 L7,9 L3,9 L3,7 L7,7 Z",
			"-" => "M3,7 L13,7 L13,9 L3,9 Z",
			">" => "M4,4 L10,8 L4,12 Z M10,4 L13,4 L13,12 L10,12 Z",
			_ => "M7,3 L9,3 L9,10 L7,10 Z M7,12 L9,12 L9,14 L7,14 Z",
		};
	}
}
