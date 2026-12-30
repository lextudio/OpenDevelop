// The extension point for what a designer does to the IDE's other documents: generating and finding event handlers in
// the code behind a design file. The generic design view (ContributedDesignerViewContent) owns the design surface; the
// provider an extension declares (Designer.CodeBehind) owns the framework's handler code. It runs in the IDE, so a
// designer that has one is an in-process extension for now. See doc/technotes/designer-extensibility.md.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>Why <see cref="DesignerCodeBehindProvider.DocumentChangedAsync"/> runs.</summary>
public enum DesignerCodeBehindChange
{
	/// <summary>An accepted edit, undo or redo changed the document.</summary>
	Edited,
	/// <summary>An event was bound to a handler, or the user asked to go to the handler an event already has (the document
	/// is then unchanged); <see cref="DesignerCodeBehindContext.BoundHandler"/> names it.</summary>
	EventBound,
	/// <summary>The document is being saved: the provider brings everything in step, whatever it cached.</summary>
	Saved,
}

/// <summary>What a provider can see and do; one per design view.</summary>
public abstract class DesignerCodeBehindContext
{
	/// <summary>The design file.</summary>
	public abstract string FileName { get; }

	/// <summary>The document text as the host holds it now.</summary>
	public abstract string Text { get; }

	/// <summary>The handler just bound, for <see cref="DesignerCodeBehindChange.EventBound"/>; otherwise null.</summary>
	public abstract string? BoundHandler { get; }

	/// <summary>Calls one of the host's own methods for this document; the session and document ids are added.</summary>
	public abstract Task<T> InvokeHostAsync<T>(string method, IReadOnlyDictionary<string, object?> arguments);

	/// <summary>Shows a message under the design surface until another one replaces it or the text of the document changes.</summary>
	public abstract void Report(string message);

	/// <summary>Opens a file of the solution with the caret on a line (1-based), as going to a handler does.</summary>
	public abstract void OpenFile(string fileName, int line);
}

/// <summary>An extension's code-behind support for one design file type. Every member has a do-nothing default. The members run
/// on the UI thread, one at a time, and must not block it: await the host.</summary>
public abstract class DesignerCodeBehindProvider
{
	/// <summary>
	/// Binds an event the provider handles itself instead of the host writing it into the document (GTK's composite
	/// templates connect signals in their C# class, never in the .ui). True means bound (or cleared, for an empty
	/// handler); false means the host binds it as usual.
	/// </summary>
	public virtual Task<bool> TryBindEventAsync(DesignerCodeBehindContext context, DesignerElementNode element, string eventName, string handler) => Task.FromResult(false);

	/// <summary>Finds what a rename of an element changes in the code, before the host renames it in the document. The design
	/// view applies it once the document is renamed, and takes it back and does it again with that step of the history. Null:
	/// the code does not name the element. An <see cref="ArgumentException"/> refuses the new name, with its message.</summary>
	public virtual Task<DesignerCodeRename?> PrepareRenameAsync(DesignerCodeBehindContext context, DesignerElementNode element, string newName)
		=> Task.FromResult<DesignerCodeRename?>(null);

	/// <summary>Keeps the code behind in step after the document changed, and goes to a newly bound handler.</summary>
	public virtual Task DocumentChangedAsync(DesignerCodeBehindContext context, DesignerCodeBehindChange change) => Task.CompletedTask;

	/// <summary>Handlers bound outside the document (see <see cref="TryBindEventAsync"/>), shown in the Events pad as if the
	/// document named them: (element id, event name, handler).</summary>
	public virtual IEnumerable<(string ElementId, string EventName, string Handler)> ReadBoundEvents(DesignerCodeBehindContext context, DesignerElementNode root)
		=> Array.Empty<(string, string, string)>();
}
