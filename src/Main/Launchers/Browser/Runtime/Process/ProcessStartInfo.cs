using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace System.Diagnostics;

/// <summary>
/// What to start, which a browser's .NET refuses to even describe. The IDE passes it around before it asks its
/// IProgramProcessStarter to start something.
/// </summary>
public sealed class ProcessStartInfo
{
	readonly Dictionary<string, string?> environment = new(StringComparer.Ordinal);
	Variables? variables;
	string fileName = "", arguments = "", workingDirectory = "", verb = "", userName = "", domain = "";

	public ProcessStartInfo()
	{
		foreach (DictionaryEntry variable in System.Environment.GetEnvironmentVariables())
			environment[(string)variable.Key] = (string?)variable.Value;
	}

	public ProcessStartInfo(string fileName) : this() => FileName = fileName;
	public ProcessStartInfo(string fileName, string? arguments) : this(fileName) => Arguments = arguments ?? "";

	public ProcessStartInfo(string fileName, IEnumerable<string> arguments) : this(fileName)
	{
		foreach (string argument in arguments)
			ArgumentList.Add(argument);
	}

	public string FileName { get => fileName; set => fileName = value ?? ""; }
	public string Arguments { get => arguments; set => arguments = value ?? ""; }
	public string WorkingDirectory { get => workingDirectory; set => workingDirectory = value ?? ""; }
	public string Verb { get => verb; set => verb = value ?? ""; }
	public string UserName { get => userName; set => userName = value ?? ""; }
	public string Domain { get => domain; set => domain = value ?? ""; }
	public string? PasswordInClearText { get; set; }
	public string[] Verbs => [];
	public Collection<string> ArgumentList { get; } = new();
	public IDictionary<string, string?> Environment => environment;
	public StringDictionary EnvironmentVariables => variables ??= new Variables(environment);

	public bool UseShellExecute { get; set; }
	public bool CreateNoWindow { get; set; }
	public bool CreateNewProcessGroup { get; set; }
	public bool ErrorDialog { get; set; }
	public IntPtr ErrorDialogParentHandle { get; set; }
	public bool LoadUserProfile { get; set; }
	public bool UseCredentialsForNetworkingOnly { get; set; }
	public bool RedirectStandardInput { get; set; }
	public bool RedirectStandardOutput { get; set; }
	public bool RedirectStandardError { get; set; }
	public Encoding? StandardInputEncoding { get; set; }
	public Encoding? StandardOutputEncoding { get; set; }
	public Encoding? StandardErrorEncoding { get; set; }
	public SafeFileHandle? StandardInputHandle { get; set; }
	public SafeFileHandle? StandardOutputHandle { get; set; }
	public SafeFileHandle? StandardErrorHandle { get; set; }
	public ProcessWindowStyle WindowStyle { get; set; }

	/// <summary>The older view of the same variables.</summary>
	sealed class Variables(Dictionary<string, string?> values) : StringDictionary
	{
		public override int Count => values.Count;
		public override bool IsSynchronized => false;
		public override object SyncRoot => values;
		public override ICollection Keys => values.Keys;
		public override ICollection Values => values.Values;
		public override string? this[string key] { get => values.GetValueOrDefault(key); set => values[key] = value; }
		public override void Add(string key, string? value) => values.Add(key, value);
		public override void Clear() => values.Clear();
		public override bool ContainsKey(string key) => values.ContainsKey(key);
		public override bool ContainsValue(string? value) => values.ContainsValue(value);
		public override void Remove(string key) => values.Remove(key);
		public override void CopyTo(Array array, int index) => ((ICollection)values).CopyTo(array, index);

		public override IEnumerator GetEnumerator()
		{
			foreach (var pair in values)
				yield return new DictionaryEntry(pair.Key, pair.Value);
		}
	}
}

public enum ProcessWindowStyle
{
	Normal = 0,
	Hidden = 1,
	Minimized = 2,
	Maximized = 3,
}
