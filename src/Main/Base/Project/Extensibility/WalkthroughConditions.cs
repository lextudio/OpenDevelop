using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>Conditions that complete a step in the walkthroughs of the IDE and of its add-ins.</summary>
	public static class WalkthroughConditions
	{
		/// <summary>A document whose file name matches has changes: the user works on it.</summary>
		public static ActivationConstraint Editing(string fileNamePattern)
			=> ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, fileNamePattern) & ShellExtension.DocumentNeedsSaving;

		/// <summary>The user's program runs under a debugger, the managed one or that of a Node program or a page in a browser.</summary>
		public static ActivationConstraint ProgramRuns => ShellExtension.IsDebugging | ShellExtension.ExternalSession;

		/// <summary>That program stands at a breakpoint or a step.</summary>
		public static ActivationConstraint ProgramPaused => ShellExtension.DebuggeePaused;
	}
}
