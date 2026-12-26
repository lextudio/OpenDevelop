namespace OpenDevelop.Launchers.iPad;

/// <summary>What the IDE sends to the second runtime. The number of the run follows, then the data.</summary>
enum ProgramOrder : byte
{
	/// <summary>The folder; the arguments, with the program's assembly first; the environment as NAME=value.</summary>
	Start,
	/// <summary>A line, or a key, that the program asked for.</summary>
	Input,
	EndOfInput,
	/// <summary>The program gets no further, but a thread that computes in a library or waits outside of .NET goes on until it returns.</summary>
	Kill,
	/// <summary>The size and the input of the window of a WPF program.</summary>
	Window,
}
