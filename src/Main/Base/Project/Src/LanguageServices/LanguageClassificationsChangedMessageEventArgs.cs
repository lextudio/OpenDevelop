#nullable enable
using System;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// A language service has new classifications for <see cref="FileName"/> that it found on its own, not in answer to a
	/// request, such as the code a C/C++ server's preprocessor leaves out: editors of that file ask for their semantic
	/// tokens again. May be sent on any thread.
	/// </summary>
	public sealed class LanguageClassificationsChangedMessageEventArgs : EventArgs
	{
		public LanguageClassificationsChangedMessageEventArgs(string fileName)
		{
			FileName = fileName ?? throw new ArgumentNullException(nameof(fileName));
		}

		/// <summary>The file's full path.</summary>
		public string FileName { get; }
	}
}
