// The control mapper of a designer whose framework the IDE knows nothing about: the concepts come from the host's
// handshake (DesignerCapabilities.ControlConcepts), so the Toolbox categories and Outline glyphs need no IDE-side code.

using System;
using System.Collections.Generic;
using ICSharpCode.SharpDevelop.Designer.Presentation;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

public sealed class HostControlMapper : IDesignerControlMapper
{
	IReadOnlyDictionary<string, string> concepts = new Dictionary<string, string>();

	public HostControlMapper(string frameworkName) => FrameworkName = frameworkName;

	public string FrameworkName { get; }

	public bool IsEmpty => concepts.Count == 0;

	/// <summary>Takes the concepts a (new) host reported; a host that reports none leaves every type "Other".</summary>
	public void Update(IReadOnlyDictionary<string, string>? hostConcepts)
		=> concepts = hostConcepts == null ? new Dictionary<string, string>() : new Dictionary<string, string>(hostConcepts, StringComparer.Ordinal);

	public string? GetConcept(string typeName) => typeName != null && concepts.TryGetValue(typeName, out var concept) ? concept : null;

	public string? GetCategory(string typeName) => null;
}
