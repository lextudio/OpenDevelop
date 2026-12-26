using System;

namespace ICSharpCode.FormsDesigner.OutOfProcess
{
	/// <summary>A message in the status bar that goes away again, but only while no one else has written there since.</summary>
	/// <param name="current">The message that is shown now.</param>
	/// <param name="set">Shows a message, or the usual one for null.</param>
	public sealed class StatusNote(Func<string> current, Action<string> set)
	{
		string shown;

		public void Show(string message)
		{
			set(message);
			shown = current();
		}

		public void Clear()
		{
			if (shown == null) return;
			var mine = current() == shown;
			shown = null;
			if (mine) set(null);
		}
	}
}
