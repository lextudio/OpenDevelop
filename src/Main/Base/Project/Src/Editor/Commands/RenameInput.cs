#nullable enable
using System;
using System.ComponentModel;
using System.Threading.Tasks;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Editor.Commands
{
	/// <summary>
	/// The new name for a symbol and the choices for the rename, while the user types them over the name in the editor.
	/// <see cref="RenameBox"/> shows it.
	/// </summary>
	internal sealed class RenameInput : INotifyPropertyChanged
	{
		readonly Func<string, Task<bool>> isValidIdentifier;
		readonly TaskCompletionSource<bool> completion = new();
		string newName;
		string? error;
		bool isChecking;

		/// <param name="offset">Where the command was called. The rename is for the symbol there, wherever the caret is at the end.</param>
		/// <param name="isValidIdentifier">The answer of the language, which also knows its keywords. Asked once, by <see cref="AcceptAsync"/>.</param>
		public RenameInput(string oldName, int offset, bool hasOverloadChoice, Func<string, Task<bool>> isValidIdentifier)
		{
			OldName = newName = oldName;
			Offset = offset;
			HasOverloadChoice = hasOverloadChoice;
			this.isValidIdentifier = isValidIdentifier;
		}

		public event PropertyChangedEventHandler? PropertyChanged;

		/// <summary>The input has ended, before <see cref="Completion"/> goes on.</summary>
		public event EventHandler? Finished;

		public string OldName { get; }
		public int Offset { get; }
		public bool HasOverloadChoice { get; }

		// All three are off at first, as in Visual Studio.
		public bool RenameOverloads { get; set; }
		public bool RenameInComments { get; set; }
		public bool RenameInStrings { get; set; }

		/// <summary>Whether to rename. Fails when the language could not be asked.</summary>
		public Task<bool> Completion => completion.Task;

		public string NewName {
			get => newName;
			set {
				if (newName == value)
					return;
				newName = value;
				OnPropertyChanged(nameof(NewName));
				// Only the shape: the language service is not asked at each key.
				Error = RenameSymbolCommand.IsIdentifierShaped(value, OldName) ? null : StringParser.Parse("${res:SharpDevelop.Refactoring.InvalidName}");
			}
		}

		/// <summary>Why the name cannot be taken, or null.</summary>
		public string? Error {
			get => error;
			private set {
				if (error == value)
					return;
				error = value;
				OnPropertyChanged(nameof(Error));
			}
		}

		/// <summary>The language is being asked about the name, which must not change meanwhile.</summary>
		public bool IsChecking {
			get => isChecking;
			private set {
				isChecking = value;
				OnPropertyChanged(nameof(IsChecking));
			}
		}

		/// <summary>Ends the input with the new name, unless it is wrong: then <see cref="Error"/> says why and the input goes on.</summary>
		public async Task AcceptAsync()
		{
			if (Completion.IsCompleted || IsChecking || Error != null)
				return;
			if (NewName == OldName) {
				Cancel();
				return;
			}
			bool isValid;
			IsChecking = true;
			try {
				isValid = await isValidIdentifier(NewName);
			} catch (Exception ex) {
				if (completion.TrySetException(ex))
					Finished?.Invoke(this, EventArgs.Empty);
				return;
			} finally {
				IsChecking = false;
			}
			if (Completion.IsCompleted)
				return; // cancelled meanwhile
			if (isValid)
				Finish(true);
			else
				Error = StringParser.Parse("${res:SharpDevelop.Refactoring.InvalidIdentifier}", new StringTagPair("Name", NewName));
		}

		public void Cancel() => Finish(false);

		void Finish(bool rename)
		{
			if (Completion.IsCompleted)
				return;
			// The box goes first: the rename changes the text below it.
			Finished?.Invoke(this, EventArgs.Empty);
			completion.TrySetResult(rename);
		}

		void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

		/// <summary>
		/// The place of the symbol's name around an offset. The text can have another form of the name there, for example
		/// "Obsolete" for ObsoleteAttribute: then it is the word at the offset, which may be empty.
		/// </summary>
		internal static (int Start, int Length) FindName(string text, int offset, string name)
		{
			int start = offset, end = offset;
			while (start > 0 && IsWordPart(text[start - 1]))
				start--;
			while (end < text.Length && IsWordPart(text[end]))
				end++;
			if (!string.Equals(text[start..end], name, StringComparison.OrdinalIgnoreCase)) {
				// A name with "-" or "." (CSS) is more than one word.
				for (int i = Math.Min(offset, text.Length - name.Length); i >= Math.Max(0, offset - name.Length); i--) {
					if (string.CompareOrdinal(text, i, name, 0, name.Length) == 0 && i <= start && i + name.Length >= end)
						return (i, name.Length);
				}
			}
			return (start, end - start);

			static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c == '_';
		}
	}
}
