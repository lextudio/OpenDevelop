using ICSharpCode.SharpDevelop.LanguageServices;

namespace ICSharpCode.SharpDevelop.Roslyn
{
	/// <summary>
	/// Completion, parameter help and formatting while typing for C# and Visual Basic, from the Roslyn service the
	/// <see cref="LanguageServiceRegistry"/> has for the file. Words and member access always ask for a list; at the other
	/// characters the service names, Roslyn decides whether one opens.
	/// </summary>
	public class RoslynCodeCompletionBinding : LanguageServiceCodeCompletionBinding
	{
		protected override bool IsTriggerCharacter(char ch) => char.IsLetter(ch) || ch is '_' or '.';
	}
}
