#nullable enable
using System;
using System.Collections.Generic;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>The files of a form by the names under which the design host was given them. A file can get another name while the form is
	/// open, and the host goes on using the old one until it is given the documents again.</summary>
	sealed class HostFileNames<T> where T : class
	{
		// Old names stay: an answer to an earlier request can still use them.
		readonly Dictionary<string, T> files = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>The host is given the file under this name.</summary>
		public string Give(T file, string name)
		{
			files[name] = file;
			return name;
		}

		/// <summary>The file that the host means, or null when it was not given one of this name.</summary>
		public T? Find(string? name) => name != null && files.TryGetValue(name, out var file) ? file : null;
	}
}
