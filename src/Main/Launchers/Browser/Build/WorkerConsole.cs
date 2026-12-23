using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>
/// A browser's Console throws when it is asked for its encodings, for redirection or for Ctrl+C, which MSBuild does at its start. It
/// keeps the answers in private fields: with values there, nobody asks the browser.
/// </summary>
static class WorkerConsole
{
	public static void Prepare()
	{
		foreach (FieldInfo field in typeof(Console).GetFields(BindingFlags.Static | BindingFlags.NonPublic)) {
			if (field.FieldType == typeof(Encoding))
				field.SetValue(null, new UTF8Encoding(false));
			else if (field.FieldType == typeof(StrongBox<bool>))
				field.SetValue(null, new StrongBox<bool>(true)); // Redirected.
			else if (field.FieldType == typeof(PosixSignalRegistration))
				field.SetValue(null, NoRegistration());
		}
		// The last handler that goes would give up the registration.
		Console.CancelKeyPress += (_, _) => { };
	}

	static object NoRegistration()
	{
		object none = RuntimeHelpers.GetUninitializedObject(typeof(PosixSignalRegistration));
		GC.SuppressFinalize(none);
		return none;
	}
}
