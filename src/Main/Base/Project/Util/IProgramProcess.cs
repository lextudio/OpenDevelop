#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// Starts programs whose input and output the IDE handles itself; <see cref="Gui.ITerminalProcessStarter"/> is the counterpart for a
/// program in a terminal. Where the operating system lets the IDE start no processes, register one with
/// <c>SD.Services.AddService(typeof(IProgramProcessStarter), ...)</c>; without one, programs are child processes
/// (<see cref="ChildProcessStarter"/>).
/// </summary>
public interface IProgramProcessStarter
{
	/// <summary>Starts a program. Throws what <see cref="System.Diagnostics.Process.Start()"/> throws when it cannot be started.</summary>
	IProgramProcess Start(ProgramProcessStart start);

	/// <summary>Whether it starts the program that it is given, as a process of its own. False when something in the IDE's process does the work
	/// instead, such as the smaller git of the web version.</summary>
	bool StartsProcesses => false;
}

/// <summary>A program that was started. The members may be called from any thread.</summary>
/// <remarks><see cref="IDisposable.Dispose"/> closes the streams that were not taken over and does not end the program.</remarks>
public interface IProgramProcess : IDisposable
{
	/// <summary>The process id, or null when the program is not a process of the operating system.</summary>
	int? ProcessId { get; }

	/// <summary>
	/// Completes with the exit code; never faults and is never cancelled. Output may still be unread then: the streams deliver all of it
	/// before they end.
	/// </summary>
	Task<int> Exit { get; }

	/// <summary>Whether the program ended within that time; -1 waits without limit, 0 only asks. <see cref="Exit"/> has completed when this returns true.</summary>
	bool WaitForExit(int millisecondsTimeout);

	/// <summary>Ends the program without waiting for its end; does nothing when it has ended.</summary>
	/// <param name="entireProcessTree">Also ends what the program has started.</param>
	void Kill(bool entireProcessTree);

	/// <summary>Null unless <see cref="ProgramProcessStart.RedirectInput"/> was set.</summary>
	Stream? StandardInput { get; }

	/// <summary>Null when the output is not redirected.</summary>
	Stream? StandardOutput { get; }

	/// <summary>Null unless <see cref="ProgramOutput.Separate"/> or <see cref="ProgramOutput.ErrorOnly"/> was asked for.</summary>
	Stream? StandardError { get; }
}

/// <summary>Which output of a program the IDE reads. The rest goes where the IDE's own output goes.</summary>
public enum ProgramOutput
{
	None,
	OutputOnly,
	ErrorOnly,
	/// <summary>Two streams.</summary>
	Separate,
	/// <summary>Both in <see cref="IProgramProcess.StandardOutput"/>, in the order the program wrote them.</summary>
	Combined,
}

/// <summary>What an <see cref="IProgramProcessStarter"/> starts.</summary>
public sealed class ProgramProcessStart
{
	public required string Executable { get; init; }

	public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();

	/// <summary>
	/// The arguments as one text, for Windows, where a program parses its command line itself. Null: made from <see cref="Arguments"/>, which
	/// are always set. Other systems do not use it.
	/// </summary>
	public string? WindowsArguments { get; init; }

	/// <summary>Null or empty: that of the IDE.</summary>
	public string? WorkingDirectory { get; init; }

	/// <summary>The complete environment, not only additions to the IDE's. Null: that of the IDE.</summary>
	public IEnumerable<KeyValuePair<string, string>>? Environment { get; init; }

	public bool RedirectInput { get; init; }

	public ProgramOutput Output { get; init; }

	/// <summary>On Windows, a console program gets no window of its own.</summary>
	public bool CreateNoWindow { get; init; } = true;
}
