namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>What the IDE sends to a program, or to the debugger with its program.</summary>
interface IRun
{
	/// <param name="text">Null is the end of the input.</param>
	void Input(string? text);
	/// <summary>A message for the debug adapter.</summary>
	void Debug(string message);
	void Kill();
}
