using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>Shows a modal choice and returns the index of the clicked button (-1 when closed); see <see cref="IMessageService.ShowCustomDialog"/>.</summary>
	public delegate int TrustDialog(string caption, string text, int acceptButtonIndex, int cancelButtonIndex, string[] buttons);

	/// <summary>The dialogs and decisions of Workspace Trust. See doc/technotes/workspace-trust.md.</summary>
	public static class WorkspaceTrustPrompt
	{
		static int DefaultDialog(string caption, string text, int acceptButtonIndex, int cancelButtonIndex, string[] buttons)
			=> SD.MessageService.ShowCustomDialog(caption, text, acceptButtonIndex, cancelButtonIndex, buttons);

		/// <summary>
		/// Asks whether to trust <paramref name="root"/>. Returns true when it is trusted afterwards.
		/// A root that is too broad to trust (a filesystem root, the user profile) is not offered, nor is its parent.
		/// </summary>
		public static bool Ask(IWorkspaceTrustService trust, string root, TrustDialog dialog = null)
		{
			dialog ??= DefaultDialog;

			var trustable = new List<string>();
			if (trust.CanTrustRoot(root)) {
				trustable.Add(root);
				string parent = Path.GetDirectoryName(root);
				if (!string.IsNullOrEmpty(parent) && trust.CanTrustRoot(parent))
					trustable.Add(parent);
			}

			// A product without projects has no builds, designers or tests to warn about.
			string text = string.Format(!ShellProduct.SupportsProjects ? WorkspaceTrust.Text("WorkspaceTrust.Prompt.FolderText",
				"OpenDevelop is about to open the folder:\n\n{0}\n\n"
				+ "Language servers and terminals can run code that lives in this folder. In Restricted Mode its files open with "
				+ "basic syntax highlighting only, and no terminal starts in it.\n\n"
				+ "Trust the folder only if you know where it came from.") : WorkspaceTrust.Text("WorkspaceTrust.Prompt.Text",
				"OpenDevelop is about to open a solution from:\n\n{0}\n\n"
				+ "Build tools, analyzers, designers, debuggers and test hosts can run code that lives in this folder. "
				+ "In Restricted Mode OpenDevelop is a text editor with basic syntax highlighting for this solution: "
				+ "no code completion or other semantic analysis, no designers (code view only), "
				+ "no build, run, debug or tests, no analyzers or source generators, and no terminals.\n\n"
				+ "Trust the folder only if you know where it came from."), root);

			var buttons = new List<string>();
			if (trustable.Count > 0)
				buttons.Add(WorkspaceTrust.Text("WorkspaceTrust.TrustFolder", "Trust Folder"));
			if (trustable.Count > 1)
				buttons.Add(WorkspaceTrust.Text("WorkspaceTrust.TrustParentFolder", "Trust Parent Folder"));
			buttons.Add(WorkspaceTrust.Text("WorkspaceTrust.RestrictedMode", "Restricted Mode"));
			int restricted = buttons.Count - 1;
			string caption = WorkspaceTrust.Text("WorkspaceTrust.Prompt.Caption", "Do you trust the authors of this folder?");

			int answer = dialog(caption, text, restricted, restricted, buttons.ToArray());
			if (answer < 0 || answer >= trustable.Count)
				return false;
			trust.Trust(trustable[answer]);
			return true;
		}

		/// <summary>Records the decision for a solution or project about to open and makes it the current workspace.</summary>
		/// <param name="decidedRoot">The root of the open solution when this one is only reloaded: the user has answered for it, and Restricted Mode stays.</param>
		public static void Establish(IWorkspaceTrustService trust, string solutionOrProjectFile, TrustDialog dialog = null, string decidedRoot = null)
		{
			if (trust == null)
				return;
			string root = trust.GetTrustRoot(solutionOrProjectFile);
			if (trust.IsEnabled && root != decidedRoot && trust.GetState(root) == TrustState.Restricted)
				Ask(trust, root, dialog);
			trust.SetCurrentWorkspace(root);
			if (trust.IsEnabled && trust.CurrentState == TrustState.Restricted) {
				LoggingService.Info("Opening " + solutionOrProjectFile + " in Restricted Mode.");
				try {
					// A ${res:} reference, not the text: the status bar shows it again when the UI language changes, and
					// the solution may open before the chosen language is loaded (StringResources.resx has the English).
					SD.StatusBar.SetMessage(StatusMessage);
				} catch (Exception) {
				}
			}
		}

		const string StatusMessage = "${res:WorkspaceTrust.StatusMessage}";

		/// <summary>Takes the message about Restricted Mode off the status bar once that is over. Any other message stays.</summary>
		public static void ClearStatusMessage(IWorkspaceTrustService trust, IStatusBarService statusBar)
		{
			if (statusBar != null && (!trust.IsEnabled || trust.CurrentState == TrustState.Trusted)
			    && statusBar.CurrentMessage == StringParser.Parse(StatusMessage))
				statusBar.SetMessage("${res:MainWindow.StatusBar.ReadyMessage}");
		}

		/// <summary>Revokes stored roots. Returns true when the open workspace loses its persisted grant at restart.</summary>
		public static bool Revoke(IWorkspaceTrustService trust, IEnumerable<string> roots)
		{
			string workspace = trust.CurrentWorkspaceRoot;
			bool wasTrusted = workspace != null && StoredRootsCover(trust, workspace);
			foreach (string root in roots.ToList())
				trust.Revoke(root);
			return wasTrusted && !StoredRootsCover(trust, workspace);
		}

		static bool StoredRootsCover(IWorkspaceTrustService trust, string workspace)
		{
			var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
			string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
			return trust.TrustedRoots.Any(root => {
				string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
				return string.Equals(path, full, comparison) || path.StartsWith(Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar, comparison);
			});
		}
	}
}
