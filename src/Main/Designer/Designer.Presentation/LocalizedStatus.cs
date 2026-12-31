using System;
using System.Windows;

using ICSharpCode.Core.Presentation;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>A status line that is written again when the user changes the language of the IDE.</summary>
public sealed class LocalizedStatus : IWeakEventListener
{
	readonly Func<string> get;
	readonly Action<string> set;
	Func<string>? text;
	string? shown;

	/// <summary>The owner keeps this object as long as its line is shown; the language service does not.</summary>
	public LocalizedStatus(Func<string> get, Action<string> set)
	{
		this.get = get;
		this.set = set;
		LanguageChangeWeakEventManager.AddListener(this);
	}

	/// <summary>Shows what <paramref name="text"/> says in the present language.</summary>
	public void Show(Func<string> text)
	{
		this.text = text;
		set(shown = text());
	}

	public bool ReceiveWeakEvent(Type managerType, object sender, EventArgs e)
	{
		// Another text has been written over it meanwhile.
		if (text != null && get() == shown)
			Show(text);
		return true;
	}
}
