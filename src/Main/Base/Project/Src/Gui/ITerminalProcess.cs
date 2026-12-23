using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// Starts programs that talk to a terminal. Where the operating system gives the IDE no pseudo-terminal of the usual kind, register
/// one with <c>SD.Services.AddService(typeof(ITerminalProcessStarter), ...)</c> before the first terminal opens; without one the
/// Terminal add-in uses its own (doc/technotes/terminal.md).
/// </summary>
public interface ITerminalProcessStarter
{
	/// <summary>The shells to offer, the default one first. This list decides which shell exists: an entry need not be a file.</summary>
	IReadOnlyList<string> Shells { get; }

	/// <summary>
	/// Starts a program. An exception reaches the caller of <see cref="ITerminalHost.StartProgramAsync"/>. A program that does not exist may
	/// also show as one that ends at once with an exit code other than 0, as with the desktop's starter on macOS and Linux.
	/// </summary>
	Task<ITerminalProcess> StartAsync(TerminalProcessStart start, CancellationToken cancellationToken);
}

/// <summary>A program and its terminal. The members may be called from any thread.</summary>
/// <remarks><see cref="IDisposable.Dispose"/> is called once, when the terminal closes, also after the program's end. It ends a program that still runs.</remarks>
public interface ITerminalProcess : IDisposable
{
	/// <summary>The process id, or null when the program is not a process of the operating system.</summary>
	int? ProcessId { get; }

	/// <summary>The folder the program is in now, or null when that is unknown.</summary>
	string CurrentDirectory { get; }

	/// <summary>
	/// Completes with the exit code; never faults and is never cancelled. Output may still be unread then:
	/// <see cref="ReadAsync"/> delivers all of it before it answers 0.
	/// </summary>
	Task<int> Exit { get; }

	/// <summary>Reads output; 0 at its end.</summary>
	ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);

	/// <summary>
	/// Input for the program. May cut a character or an escape sequence in two. Must not wait for output to be read: the terminal
	/// writes its own replies while it processes output.
	/// </summary>
	void Write(ReadOnlySpan<byte> data);

	void Resize(int columns, int rows);

	/// <summary>Ends the program; does nothing when it has ended.</summary>
	void Kill();
}

/// <summary>What an <see cref="ITerminalProcessStarter"/> starts.</summary>
public sealed class TerminalProcessStart
{
	public string Executable { get; init; }
	/// <summary>
	/// Null: <see cref="Executable"/> is a shell the user opens, a login shell where there is such a thing. An empty list: a program without
	/// arguments, to which the starter adds none.
	/// </summary>
	public IReadOnlyList<string> Arguments { get; init; }
	public string WorkingDirectory { get; init; }
	/// <summary>The complete environment, not only additions to the IDE's.</summary>
	public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
	public int Columns { get; init; }
	public int Rows { get; init; }
}
