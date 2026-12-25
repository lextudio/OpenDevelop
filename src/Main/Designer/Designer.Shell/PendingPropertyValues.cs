// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Collections.Generic;

namespace ICSharpCode.SharpDevelop.Designer.Shell;

/// <summary>
/// The property values a designer has sent to its host and that the host has not answered yet. The Properties pad can build its
/// rows anew in that time, for an edit that landed before: from the host's last state alone they would show the value before the
/// user's last edit, and a row that writes several parts at once (a font, a padding) would then undo that edit with the next one.
/// </summary>
/// <typeparam name="TElement">How the designer names an element.</typeparam>
public sealed class PendingPropertyValues<TElement>
{
	readonly List<Entry> entries = new();

	/// <summary>Remembers a value until the result is disposed: when the host's answer is about to be shown, or when it refused.</summary>
	public IDisposable Begin(TElement element, string property, string value)
	{
		var entry = new Entry(this, element, property, value);
		lock (entries) entries.Add(entry);
		return entry;
	}

	/// <summary>The value sent last for a property; null when none is on its way.</summary>
	public string? Find(Func<TElement, bool> isElement, string property)
	{
		lock (entries)
			return entries.FindLast(entry => entry.Property == property && isElement(entry.Element))?.Value;
	}

	/// <summary>Forgets every value: the host is gone, or has opened the document anew, and answers nothing sent before.</summary>
	public void Clear()
	{
		lock (entries) entries.Clear();
	}

	sealed class Entry(PendingPropertyValues<TElement> owner, TElement element, string property, string value) : IDisposable
	{
		public TElement Element => element;
		public string Property => property;
		public string Value => value;

		public void Dispose()
		{
			lock (owner.entries) owner.entries.Remove(this);
		}
	}
}
