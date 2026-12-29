// Copyright (c) LeXtudio. Licensed under the MIT license.

namespace ICSharpCode.SharpDevelop.Editor.CodeCompletion
{
	/// <summary>An editor's service that tells code from text, by the grammar that colours the file.</summary>
	public interface ITextKindService
	{
		/// <summary>
		/// Whether the character at <paramref name="offset"/> belongs to a comment, or to a string of a programming language:
		/// words there are not names. Values in XML, HTML, CSS, JSON and YAML are none of these. False when it is not known.
		/// </summary>
		bool IsPlainText(int offset);

		/// <summary>
		/// Whether the character at <paramref name="offset"/> belongs to a comment or a string, in data languages too; the
		/// code inside an interpolated string does not. Null while it is not known.
		/// </summary>
		bool? IsStringOrComment(int offset);
	}
}
