using System.Collections;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Microsoft.Win32.SafeHandles;
using OpenDevelop.Launchers.Browser;

namespace OpenDevelop.Launchers.iPad.Programs;

/// <summary>The program of the second runtime: it takes orders from Ide/ProgramRuntime.cs through one pipe and answers through another.</summary>
static class Host
{
	static readonly ConcurrentDictionary<int, ProgramContext> programs = [];
	static BinaryWriter answers = null!;
	/// <summary>Has a folder for each run, with the files that <see cref="ProgramWeaver"/> writes.</summary>
	static string copies = "";

	/// <param name="arguments">The pipe to read from, and the one to write to.</param>
	static void Main(string[] arguments)
	{
		using var orders = new BinaryReader(Open(arguments[0], FileAccess.Read));
		answers = new BinaryWriter(Open(arguments[1], FileAccess.Write));
		// An exception that nobody catches would end the IDE with the program.
		ExceptionHandling.SetUnhandledExceptionHandler(ProgramContext.TakeException);
		copies = Path.Combine(Path.GetTempPath(), "programs"); // Of the environment that ClearEnvironment takes away.
		Delete(copies); // From an earlier start of the IDE.
		while (true) {
			var order = (ProgramOrder)orders.ReadByte();
			int id = orders.ReadInt32();
			switch (order) {
				case ProgramOrder.Start:
					string folder = orders.ReadString();
					string[] program = ReadStrings(orders), environment = ReadStrings(orders);
					ClearEnvironment();
					try {
						(programs[id] = new ProgramContext()).Start(program, folder, environment, GetCopies(id), (kind, text) => Answer(id, kind, text));
					} catch (Exception e) {
						Answer(id, (int)RunMessage.Error, e.Message + "\n");
						Answer(id, (int)RunMessage.Exit, "1");
					}
					break;
				case ProgramOrder.Input:
					string text = orders.ReadString();
					if (programs.TryGetValue(id, out var reader))
						reader.Input(text);
					break;
				case ProgramOrder.EndOfInput:
					if (programs.TryGetValue(id, out reader))
						reader.Input(null);
					break;
				case ProgramOrder.Window:
					string message = orders.ReadString();
					if (programs.TryGetValue(id, out reader))
						reader.SendToWindow(message);
					break;
				case ProgramOrder.Kill:
					if (programs.TryRemove(id, out var killed)) {
						killed.Kill();
						Delete(GetCopies(id));
					}
					break;
			}
		}
	}

	static string GetCopies(int id) => Path.Combine(copies, id.ToString());

	/// <summary>The program stays loaded. Without its symbols a debugger does not take it for the next run of the same program.</summary>
	static void Delete(string folder)
	{
		try {
			if (Directory.Exists(folder))
				Directory.Delete(folder, recursive: true);
		} catch (IOException) {
			// A thread of the program was loading a library.
		}
	}

	// Without a buffer, as each message goes at once.
	static FileStream Open(string handle, FileAccess access) => new(new SafeFileHandle(nint.Parse(handle), ownsHandle: true), access, bufferSize: 0);

	static string[] ReadStrings(BinaryReader reader)
	{
		var strings = new string[reader.ReadInt32()];
		for (int i = 0; i < strings.Length; i++)
			strings[i] = reader.ReadString();
		return strings;
	}

	/// <summary>The variables are those of this runtime, not of the process. A program gets its own and none of the one before.</summary>
	static void ClearEnvironment()
	{
		foreach (string name in Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(variable => (string)variable.Key))
			Environment.SetEnvironmentVariable(name, null);
	}

	static void Answer(int id, int kind, string text)
	{
		if (kind == (int)RunMessage.Exit) {
			programs.TryRemove(id, out _);
			Delete(GetCopies(id));
		}
		lock (answers) {
			answers.Write(id);
			answers.Write(kind);
			answers.Write(text);
		}
	}
}
