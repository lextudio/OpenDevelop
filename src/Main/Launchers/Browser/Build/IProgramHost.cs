using System.Reflection;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>What the debugger does otherwise than a plain run.</summary>
interface IProgramHost
{
	Assembly Load(string file);
	void Print(bool isError, string text);
	/// <summary>The program waits for input.</summary>
	void BeforeRead();
	void End(int exitCode);
}
