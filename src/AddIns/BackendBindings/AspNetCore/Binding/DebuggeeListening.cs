using System;
using ICSharpCode.AspNetCore;
using ICSharpCode.SharpDevelop.Debugging;

namespace ICSharpCode.AspNetCore.AddIn
{
	/// <summary>Reads the addresses a program names from its output while it is debugged. Made before the program starts.</summary>
	sealed class DebuggeeListening : IDisposable
	{
		readonly string program;

		public DebuggeeListening(string program)
		{
			this.program = program;
			DebuggeeOutput.Received += Read;
		}

		public ListeningAddresses Addresses { get; } = new();

		void Read(string name, string text)
		{
			if (string.Equals(name, program, StringComparison.OrdinalIgnoreCase))
				Addresses.Read(text);
		}

		public void Dispose() => DebuggeeOutput.Received -= Read;
	}
}
