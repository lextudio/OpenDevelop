using System;
using System.Collections.Generic;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// Answers an integration test queues up for the next modal prompt of a given kind.
	/// </summary>
	/// <remarks>
	/// Under <see cref="TestMode"/> no modal prompt is shown (nobody could answer it), so every prompt
	/// falls back to a safe default - which for a file picker or an input box is "cancelled", making
	/// the command behind it untestable. A test can instead enqueue the answer (the
	/// <c>od.test.queue-dialog-answer</c> DevFlow action) before triggering the command; the next
	/// prompt of that kind consumes it. Outside test mode the queue is never consulted, so a real
	/// user always gets the real dialog.
	/// </remarks>
	public static class TestDialogAnswers
	{
		/// <summary>An open-file picker: the answer is the list of chosen paths.</summary>
		public const string Files = "files";
		/// <summary>A folder picker: the answer is the chosen folder.</summary>
		public const string Folder = "folder";
		/// <summary>A text input box: the answer is the entered text.</summary>
		public const string Input = "input";
		/// <summary>A yes/no question: the answer is "yes" or "no".</summary>
		public const string Question = "question";
		/// <summary>A dialog with buttons of its own: the answer is the number of the button, from 0; the default is its cancel button.</summary>
		public const string Button = "button";
		/// <summary>A dirty-document close prompt: "cancel" keeps it open, "save" saves it; the default is discard.</summary>
		public const string SaveChanges = "save-changes";

		static readonly object gate = new object();
		static readonly Dictionary<string, Queue<string[]>> answers = new Dictionary<string, Queue<string[]>>(StringComparer.OrdinalIgnoreCase);

		public static void Enqueue(string kind, params string[] values)
		{
			if (!IsKnownKind(kind))
				throw new ArgumentException("Unknown dialog kind '" + kind + "'.", nameof(kind));
			lock (gate) {
				if (!answers.TryGetValue(kind, out var queue))
					answers[kind] = queue = new Queue<string[]>();
				queue.Enqueue(values ?? new string[0]);
			}
		}

		/// <summary>Takes the next queued answer of <paramref name="kind"/>; false when not in test mode or nothing is queued.</summary>
		public static bool TryDequeue(string kind, out string[] values)
		{
			values = null;
			if (!TestMode.IsActive)
				return false;
			lock (gate) {
				if (!answers.TryGetValue(kind, out var queue) || queue.Count == 0)
					return false;
				values = queue.Dequeue();
				return true;
			}
		}

		public static void Clear()
		{
			lock (gate)
				answers.Clear();
		}

		static readonly List<string> suppressed = new List<string>();

		/// <summary>
		/// Records the text of a prompt that test mode suppressed, so a test can assert that a command showed it
		/// (the <c>od.test.suppressed-dialogs</c> DevFlow action). Does nothing outside test mode.
		/// </summary>
		public static void RecordSuppressed(string text)
		{
			if (!TestMode.IsActive)
				return;
			lock (gate)
				suppressed.Add(text ?? string.Empty);
		}

		/// <summary>The suppressed prompts recorded so far, oldest first; <paramref name="clear"/> empties the record.</summary>
		public static string[] GetSuppressed(bool clear)
		{
			lock (gate) {
				string[] result = suppressed.ToArray();
				if (clear)
					suppressed.Clear();
				return result;
			}
		}

		static bool IsKnownKind(string kind) =>
			string.Equals(kind, Files, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(kind, Folder, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(kind, Input, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(kind, Question, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(kind, Button, StringComparison.OrdinalIgnoreCase)
			|| string.Equals(kind, SaveChanges, StringComparison.OrdinalIgnoreCase);
	}
}
