namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>The last message of a designer's code-behind provider. It is about the text it was made for, and a failure only lasts until the
/// provider has run without one.</summary>
internal sealed class CodeBehindNotice
{
	bool isFailure;

	public string? Text { get; private set; }

	/// <summary>A hint of the provider. It stays when the document is saved, so that the user can read it.</summary>
	public void Report(string message) => (Text, isFailure) = (message, false);

	public void Fail(string message) => (Text, isFailure) = (message, true);

	/// <summary>The provider has run without a failure.</summary>
	/// <returns>Whether the message has gone.</returns>
	public bool Succeeded()
	{
		if (!isFailure) return false;
		Clear();
		return true;
	}

	/// <summary>The document has another text.</summary>
	public void Clear() => (Text, isFailure) = (null, false);
}
