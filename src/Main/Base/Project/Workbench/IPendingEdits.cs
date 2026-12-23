using System;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// For a view whose edits are made by another process (a designer's host) and reach the document a moment after the
	/// user made them. Before its files are saved or its window closes, the IDE lets such edits land.
	/// </summary>
	[ViewContentService]
	public interface IPendingEdits
	{
		/// <summary>Whether an edit of the user is not in the document yet. The file need not be dirty in that case.</summary>
		bool HasPendingEdits { get; }

		/// <summary>
		/// Completes when the edits made so far are in the document, and fails when one of them could not be made. It must
		/// complete in any case, also when the view is closed or its host has ended.
		/// </summary>
		Task WhenEditsLandedAsync();
	}
}
