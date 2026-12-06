namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
	/// <summary>Completion for files served by an external language server (TypeScript, Blueprint, ...): the
	/// punctuation that opens member/attribute/value lists in those languages, and any letter. A file type can name its
	/// own punctuation instead (the codon's <c>triggerCharacters</c>), for a language service whose language needs other
	/// characters, such as gettext's <c>#,</c> flags.</summary>
	public sealed class LspCodeCompletionBinding : LanguageServiceCodeCompletionBinding
	{
		public const string DefaultTriggerCharacters = "<.:=";

		readonly string triggerCharacters;

		public LspCodeCompletionBinding() : this(DefaultTriggerCharacters)
		{
		}

		public LspCodeCompletionBinding(string triggerCharacters)
		{
			this.triggerCharacters = triggerCharacters ?? DefaultTriggerCharacters;
		}

		protected override bool IsTriggerCharacter(char ch)
			=> triggerCharacters.IndexOf(ch) >= 0 || char.IsLetter(ch) || ch == '_';
	}
}
