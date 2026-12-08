using System;
using System.IO;
using System.Reflection;

namespace OpenDevelop.DebuggerVisualizers
{
	/// <summary>
	/// The entry points the IDE calls in the program being debugged, through the debugger's expression evaluator. Data
	/// crosses as base64 text, the one kind of value every evaluator returns whole.
	/// </summary>
	public static class ObjectSourceAgent
	{
		/// <summary>
		/// Runs the object source <paramref name="sourceTypeName"/> from <paramref name="sourceAssemblyPath"/> on
		/// <paramref name="target"/>: <see cref="VisualizerObjectSource.GetData"/> when <paramref name="message"/> is null,
		/// otherwise <see cref="VisualizerObjectSource.TransferData"/> with the decoded message. Returns its output as base64.
		/// </summary>
		public static string Transfer(string sourceAssemblyPath, string sourceTypeName, object target, string? message)
		{
			VisualizerObjectSource source = Create(sourceAssemblyPath, sourceTypeName);
			using var outgoing = new MemoryStream();
			if (message == null) {
				source.GetData(target, outgoing);
			} else {
				using var incoming = new MemoryStream(Convert.FromBase64String(message), writable: false);
				source.TransferData(target, incoming, outgoing);
			}
			return Convert.ToBase64String(outgoing.ToArray());
		}

		/// <summary>The object that replaces <paramref name="target"/>, from the decoded <paramref name="message"/>.</summary>
		public static object Replace(string sourceAssemblyPath, string sourceTypeName, object target, string message)
		{
			if (message == null)
				throw new ArgumentNullException(nameof(message));
			VisualizerObjectSource source = Create(sourceAssemblyPath, sourceTypeName);
			using var incoming = new MemoryStream(Convert.FromBase64String(message), writable: false);
			return source.CreateReplacementObject(target, incoming);
		}

		static VisualizerObjectSource Create(string sourceAssemblyPath, string sourceTypeName)
		{
			if (sourceAssemblyPath == null)
				throw new ArgumentNullException(nameof(sourceAssemblyPath));
			if (sourceTypeName == null)
				throw new ArgumentNullException(nameof(sourceTypeName));
			Assembly assembly = Assembly.LoadFrom(sourceAssemblyPath);
			Type type = assembly.GetType(sourceTypeName, throwOnError: false)
				?? throw new TypeLoadException($"{assembly.GetName().Name} has no type {sourceTypeName}.");
			if (!typeof(VisualizerObjectSource).IsAssignableFrom(type) || type.IsAbstract)
				throw new InvalidOperationException(sourceTypeName + " is not a VisualizerObjectSource.");
			return (VisualizerObjectSource)Activator.CreateInstance(type)!;
		}
	}
}
