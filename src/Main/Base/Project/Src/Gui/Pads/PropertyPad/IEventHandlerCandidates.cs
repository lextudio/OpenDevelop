#nullable enable
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// Implemented by an object shown in the Properties pad that knows the methods of its code. The rows of its events then have a
/// button that lists the methods an event can call. The pad asks each time a list opens.
/// </summary>
public interface IEventHandlerCandidates
{
    /// <summary>False when the code is in a language whose methods are not known here; the rows have no button then.</summary>
    bool ListsEventHandlers { get; }

    /// <summary>The names of the methods whose parameters fit the event, sorted; called on the UI thread.</summary>
    Task<IReadOnlyList<string>> GetEventHandlersAsync(string eventName);
}
