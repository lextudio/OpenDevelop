using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// Logging for extensions. As in VisualStudio.Extensibility, an extension logs through a <see cref="TraceSource"/>; this
	/// one is named after the extension's assembly, and the IDE sends what it records to its own log (an extension that runs
	/// in its own process writes to its standard error, which the IDE logs). Keep one in a static field:
	/// <code>static readonly TraceSource Log = ExtensionLog.For(typeof(MyExtension).Assembly);</code>
	/// and write with <see cref="Debug"/>, <see cref="Info"/>, <see cref="Warn"/> and <see cref="Error"/>.
	/// </summary>
	public static class ExtensionLog
	{
		static readonly object gate = new();
		static readonly Dictionary<string, TraceSource> sources = new(StringComparer.Ordinal);
		static TraceListener? listener;

		/// <summary>The trace source of an extension's assembly; every call with the same assembly gives the same one.</summary>
		public static TraceSource For(Assembly assembly)
		{
			ArgumentNullException.ThrowIfNull(assembly);
			string name = assembly.GetName().Name ?? "Extension";
			lock (gate) {
				if (!sources.TryGetValue(name, out var source)) {
					source = new TraceSource(name, SourceLevels.All);
					source.Listeners.Clear(); // the default listener writes to a debugger, which is not the log
					if (listener != null)
						source.Listeners.Add(listener);
					sources.Add(name, source);
				}
				return source;
			}
		}

		/// <summary>
		/// Set by the process that hosts extensions: the listener every extension's trace source writes to, those made
		/// before included. An extension does not set it.
		/// </summary>
		public static TraceListener? Listener {
			get { lock (gate) return listener; }
			set {
				lock (gate) {
					foreach (var source in sources.Values) {
						if (listener != null)
							source.Listeners.Remove(listener);
						if (value != null)
							source.Listeners.Add(value);
					}
					listener = value;
				}
			}
		}

		public static void Debug(this TraceSource source, string message) => Write(source, TraceEventType.Verbose, message, null);

		public static void Info(this TraceSource source, string message) => Write(source, TraceEventType.Information, message, null);

		public static void Warn(this TraceSource source, string message, Exception? exception = null) => Write(source, TraceEventType.Warning, message, exception);

		public static void Error(this TraceSource source, string message, Exception? exception = null) => Write(source, TraceEventType.Error, message, exception);

		static void Write(TraceSource source, TraceEventType type, string message, Exception? exception)
		{
			ArgumentNullException.ThrowIfNull(source);
			if (!source.Switch.ShouldTrace(type))
				return;
			source.TraceEvent(type, 0, exception == null ? message : message + Environment.NewLine + exception);
		}
	}
}
