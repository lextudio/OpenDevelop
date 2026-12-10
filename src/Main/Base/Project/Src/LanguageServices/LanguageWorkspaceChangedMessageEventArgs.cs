#nullable enable
using System;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// The language service analyses some loaded projects differently now (their references, options or generated
	/// files changed, typically through a build), so results shown for open documents are out of date although no
	/// text changed. Sent on the main thread, after the new project data reached the language service.
	/// </summary>
	public sealed class LanguageWorkspaceChangedMessageEventArgs : EventArgs
	{
	}
}
