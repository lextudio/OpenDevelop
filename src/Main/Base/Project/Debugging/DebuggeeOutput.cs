using System;

namespace ICSharpCode.SharpDevelop.Debugging
{
	/// <summary>What the programs being debugged print, wherever it is shown: in the Terminal window or in the Debug output.</summary>
	public static class DebuggeeOutput
	{
		/// <summary>The name of the program (its assembly, without the extension) and a piece of its output, not always whole lines; on any thread.</summary>
		public static event Action<string, string> Received;

		public static void Report(string program, string text) => Received?.Invoke(program, text);
	}
}
