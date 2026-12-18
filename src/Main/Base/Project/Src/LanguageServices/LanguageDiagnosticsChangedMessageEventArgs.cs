#nullable enable
using System;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// A language service has new diagnostics for <see cref="FileName"/> that it found on its own, not in answer to an
	/// edit, such as after its project finished loading: editors of that file ask for them again. May be sent on any thread.
	/// </summary>
	public sealed class LanguageDiagnosticsChangedMessageEventArgs : EventArgs
	{
		public LanguageDiagnosticsChangedMessageEventArgs(string fileName)
		{
			FileName = fileName ?? throw new ArgumentNullException(nameof(fileName));
		}

		/// <summary>The file's full path.</summary>
		public string FileName { get; }
	}
}
