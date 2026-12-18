using System;
using System.Runtime.CompilerServices;
using ICSharpCode.AvalonEdit.Document;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Whether a document is too large for the features that read all of its text after every edit: semantic
	/// colouring, live diagnostics, OpenLens, links and inlay hints, symbol highlighting, the Task List comment scan,
	/// automatic inline completion, completion on a typed character, the context action bulb and the parser (folding, the outline). Each of them copies the text (2 bytes per character) and
	/// most send it to the language service; a 10 MB C# file never became idle with them on, while a text file of the
	/// same size opens in a second (doc/technotes/avalonedit-performance.md). TextMate colouring and everything the
	/// user asks for explicitly (completion with Ctrl+Space, Go to Definition, Find References) stay on.
	/// </summary>
	static class LargeFileMode
	{
		/// <summary>
		/// Characters above which the mode is on. A 1 MB C# file is usable with every feature on (30 ms per key); the
		/// 10 MB one is not. 3 million characters keeps generated files of a few megabytes in the normal mode.
		/// </summary>
		public const int CharacterLimit = 3_000_000;

		static readonly ConditionalWeakTable<TextDocument, object> large = new ConditionalWeakTable<TextDocument, object>();
		static readonly object marker = new object();

		public static bool IsLarge(int characters) => characters > CharacterLimit;

		/// <summary>
		/// Decides the mode from the size of the text being loaded. It is decided when a file is loaded, not while it
		/// is edited, so features do not switch on and off as a file grows past the limit under the caret.
		/// </summary>
		/// <returns>True when the mode changed.</returns>
		public static bool Decide(TextDocument document, int characters)
		{
			bool was = IsOn(document);
			bool now = IsLarge(characters);
			if (was == now)
				return false;
			if (now)
				large.Add(document, marker);
			else
				large.Remove(document);
			return true;
		}

		public static bool IsOn(TextDocument document) => document != null && large.TryGetValue(document, out _);

		/// <summary>For the IDE's document interface, which hands out the AvalonEdit document as a service.</summary>
		public static bool IsOn(IServiceProvider document) => IsOn(document?.GetService(typeof(TextDocument)) as TextDocument);
	}
}
