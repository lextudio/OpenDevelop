// Copyright (c) LeXtudio. Licensed under the MIT license.

#nullable enable

namespace ICSharpCode.SharpDevelop.Editor
{
	/// <summary>An editor's service that names the comment signs of the file's language, from the language's own configuration.</summary>
	public interface ICommentSyntaxService
	{
		/// <summary>The comment signs, or null when the language has none or is not known.</summary>
		CommentSyntax? GetCommentSyntax();
	}

	/// <param name="Line">What starts a comment to the end of the line, or null.</param>
	/// <param name="BlockStart">What starts a comment of any length, or null.</param>
	/// <param name="BlockEnd">What ends it, or null.</param>
	public sealed record CommentSyntax(string? Line, string? BlockStart, string? BlockEnd);
}
