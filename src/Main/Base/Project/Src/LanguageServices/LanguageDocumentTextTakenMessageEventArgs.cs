#nullable enable
using System;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// The language service has taken a new text of <see cref="FileName"/>, typed in its editor or written by a designer.
	/// Another open file can have an error by it, or have one mended: their editors ask again. May be sent on any thread.
	/// </summary>
	public sealed class LanguageDocumentTextTakenMessageEventArgs : EventArgs
	{
		public LanguageDocumentTextTakenMessageEventArgs(string fileName)
		{
			FileName = fileName ?? throw new ArgumentNullException(nameof(fileName));
		}

		/// <summary>The file's full path.</summary>
		public string FileName { get; }
	}
}
