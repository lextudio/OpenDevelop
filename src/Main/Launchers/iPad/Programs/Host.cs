using System.Collections;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Microsoft.Win32.SafeHandles;

namespace OpenDevelop.Launchers.iPad.Programs;

/// <summary>The program of the second runtime: it takes orders from Ide/ProgramRuntime.cs through one pipe and answers through another.</summary>
static class Host
{
	static readonly ConcurrentDictionary<int, ProgramContext> programs = [];
	static BinaryWriter answers = null!;

	/// <param name="arguments">The pipe to read from, and the one to write to.</param>
	static void Main(string[] arguments)
	{
		using var orders = new BinaryReader(Open(arguments[0], FileAccess.Read));
		answers = new BinaryWriter(Open(arguments[1], FileAccess.Write));
		// An exception that nobody catches would end the IDE with the program.
		ExceptionHandling.SetUnhandledExceptionHandler(ProgramContext.TakeException);
		while (true) {
			var order = (ProgramOrder)orders.ReadByte();
			int id = orders.ReadInt32();
			switch (order) {
				case ProgramOrder.Start:
					string folder = orders.ReadString();
					string[] program = ReadStrings(orders), environment = ReadStrings(orders);
					ClearEnvironment();
					(programs[id] = new ProgramContext()).Start(program, folder, environment, (kind, text) => Answer(id, kind, text));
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
				case ProgramOrder.Debug:
					string message = orders.ReadString();
					if (programs.TryGetValue(id, out var debugged))
						debugged.Debug(message);
					break;
				case ProgramOrder.Kill:
					if (programs.TryRemove(id, out var killed))
						killed.Kill();
					break;
			}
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
		if (kind == (int)Browser.RunMessage.Exit)
			programs.TryRemove(id, out _);
		lock (answers) {
			answers.Write(id);
			answers.Write(kind);
			answers.Write(text);
		}
	}
}
