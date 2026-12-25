#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.Core;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// The assemblies the user opened and did not close, for the next start. Not those that were opened for a stack frame or a definition: they come back
	/// with their files, and would become more in every session.
	/// </summary>
	sealed class RememberedAssemblies(Properties properties)
	{
		const string Key = "Open";
		readonly object sync = new();
		string[] waiting = Array.Empty<string>();

		/// <summary>The paths of the last session. Each stays remembered until it is <see cref="Done"/>, so that an end in between loses none.</summary>
		public IReadOnlyList<string> Restore()
		{
			lock (sync)
				return waiting = properties.GetList<string>(Key).ToArray();
		}

		/// <summary>Remembers these in place of all others, to be opened now.</summary>
		public IReadOnlyList<string> Replace(IReadOnlyList<string> files)
		{
			lock (sync) {
				waiting = files.ToArray();
				Save(Array.Empty<string>());
				return waiting;
			}
		}

		public void Done(string assemblyFile, IEnumerable<string> open)
		{
			lock (sync) {
				waiting = waiting.Where(path => path != assemblyFile).ToArray();
				Save(open);
			}
		}

		public void Save(IEnumerable<string> open)
		{
			lock (sync)
				properties.SetList(Key, open.Concat(waiting).Distinct(StringComparer.Ordinal).ToArray());
		}
	}
}
