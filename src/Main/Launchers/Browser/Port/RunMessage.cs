namespace OpenDevelop.Launchers.Browser;

/// <summary>What the worker of builds and programs tells about a run of `dotnet`. The numbers are those of its messages, also in Page/wwwroot/build.js.</summary>
enum RunMessage
{
	/// <summary>The worker takes runs from now on.</summary>
	Ready = 0,
	Output = 1,
	Error = 2,
	/// <summary>The text is the exit code.</summary>
	Exit = 3,
	ReadsLine = 4,
	ReadsKey = 5,
	/// <summary>Of the program that a debug adapter runs; <see cref="Output"/> is the adapter's own then.</summary>
	ProgramOutput = 6,
	ProgramError = 7,
	/// <summary>On the iPad: what the program says about its window.</summary>
	Window = 8,
}
