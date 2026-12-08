using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ICSharpCode.Core;
using OpenDevelop.Extensibility.DebuggerVisualizers;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// An extension's debugger visualizer (<see cref="DebuggerVisualizerProvider"/>) as its generated manifest lists it:
	/// the debugger offers it beside values of its target types and opens its content in a window.
	/// </summary>
	public sealed class ExtensionDebuggerVisualizer
	{
		/// <summary>Where generated manifests list debugger visualizers (OpenDevelop.Extensibility.Build writes the same path).</summary>
		public const string DebuggerVisualizersPath = "/OpenDevelop/Extensibility/DebuggerVisualizers";

		/// <summary>Creates a visualizer window's session; installed at startup next to the tool window one.</summary>
		/// <summary>
		/// Creates a visualizer window's session for a type, a target and the id its object source channel is registered
		/// under in <see cref="VisualizerObjectSources"/> (0 for none); installed at startup next to the tool window one.
		/// </summary>
		public static Func<Type, VisualizerTarget, int, CancellationToken, Task<ToolWindowSession>> SessionFactory { get; set; }

		readonly Codon codon;

		ExtensionDebuggerVisualizer(Codon codon)
		{
			this.codon = codon;
			TargetTypes = (codon.Properties["targetTypes"] ?? string.Empty).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
		}

		/// <summary>The visualizers the add-ins list, in AddInTree order.</summary>
		public static IReadOnlyList<ExtensionDebuggerVisualizer> All()
			=> SD.AddInTree.GetTreeNode(DebuggerVisualizersPath, false)?.Codons.Select(c => new ExtensionDebuggerVisualizer(c)).ToList()
				?? (IReadOnlyList<ExtensionDebuggerVisualizer>)Array.Empty<ExtensionDebuggerVisualizer>();

		public string Id => codon.Id;

		/// <summary>The entry's text, with resource references resolved.</summary>
		public string DisplayName => StringParser.Parse(codon.Properties["label"]);

		public IReadOnlyList<string> TargetTypes { get; }

		/// <summary>True when the visualizer opens as a modal dialog (its configuration's Style).</summary>
		public bool IsModal => string.Equals(codon.Properties["style"], "ModalDialog", StringComparison.Ordinal);

		/// <summary>
		/// The visualizer's object source, "Namespace.Type, AssemblyName", that the debugger runs in the program being
		/// debugged; null when it has none.
		/// </summary>
		public string ObjectSource => codon.Properties["objectSource"] is { Length: > 0 } source ? source : null;

		/// <summary>The object source's class name, without its assembly; null when there is none.</summary>
		public string ObjectSourceTypeName => ObjectSource is { } source ? source.Substring(0, source.IndexOf(',')).Trim() : null;

		/// <summary>
		/// The object source's assembly file, shipped in the visualizer's add-in directory; null when there is no object
		/// source or the file is missing.
		/// </summary>
		public string ObjectSourceAssemblyPath {
			get {
				if (ObjectSource is not { } source || codon.AddIn?.FileName is not { } addInFile)
					return null;
				string assemblyName = source.Substring(source.IndexOf(',') + 1).Trim();
				string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(addInFile) ?? string.Empty, assemblyName + ".dll");
				return System.IO.File.Exists(path) ? path : null;
			}
		}

		/// <summary>True for a value whose type, as the debugger reports it, is one of <see cref="TargetTypes"/>.</summary>
		public bool AppliesTo(string typeName) => DebuggerVisualizerProviderConfiguration.Matches(TargetTypes, typeName);

		/// <summary>Opens a window with the visualizer's content for <paramref name="target"/>; closing it disposes the content.</summary>
		public Window Show(VisualizerTarget target) => Show(target, null);

		/// <summary>
		/// As <see cref="Show(VisualizerTarget)"/>, with the visualizer's object source reached through
		/// <paramref name="objectSource"/> while the window is open (null for none).
		/// </summary>
		public Window Show(VisualizerTarget target, IVisualizerObjectSourceChannel objectSource)
		{
			if (target == null)
				throw new ArgumentNullException(nameof(target));
			var factory = SessionFactory ?? throw new InvalidOperationException("No extension debugger visualizer session factory is installed.");
			Type type = codon.AddIn.FindType(codon.Properties["class"])
				?? throw new InvalidOperationException("Cannot find the class of debugger visualizer " + Id);
			int objectSourceId = objectSource != null ? VisualizerObjectSources.Register(objectSource) : 0;
			ToolWindowSession session = null;
			bool closed = false;
			var content = new ExtensionToolWindowPad(type, async cancellationToken => {
				ToolWindowSession created = await factory(type, target, objectSourceId, cancellationToken).ConfigureAwait(true);
				Volatile.Write(ref session, created);
				if (!Volatile.Read(ref closed))
					Track(created);
				return created;
			});
			var window = new Window {
				Title = DisplayName + " - " + target.Name,
				Content = content.Control,
				Width = 640,
				Height = 420,
				WindowStartupLocation = WindowStartupLocation.CenterOwner,
				ShowInTaskbar = false,
				Owner = SD.Workbench?.MainWindow,
			};
			window.Closed += (_, _) => {
				Volatile.Write(ref closed, true);
				if (Volatile.Read(ref session) is { } opened)
					Untrack(opened);
				content.Dispose();
				if (objectSourceId != 0)
					VisualizerObjectSources.Unregister(objectSourceId);
			};
			if (IsModal)
				window.ShowDialog();
			else
				window.Show();
			return window;
		}

		static readonly List<ToolWindowSession> openSessions = new List<ToolWindowSession>();
		static bool listening;

		static void Track(ToolWindowSession session)
		{
			lock (openSessions) {
				openSessions.Add(session);
				if (!listening && SD.GetService<ICSharpCode.SharpDevelop.Debugging.IDebuggerService>() is { } debugger) {
					// Breaking makes the value readable again; running or stopping makes it unreadable (VS's StateChanged).
					debugger.IsProcessRunningChanged += (_, _) => NotifyOpenVisualizers(debugger.IsProcessRunning
						? VisualizerTargetStateNotification.Unavailable : VisualizerTargetStateNotification.Available);
					debugger.DebugStopped += (_, _) => NotifyOpenVisualizers(VisualizerTargetStateNotification.Unavailable);
					listening = true;
				}
			}
		}

		static void Untrack(ToolWindowSession session)
		{
			lock (openSessions)
				openSessions.Remove(session);
		}

		/// <summary>Tells every open extension visualizer's target its value changed state.</summary>
		public static void NotifyOpenVisualizers(VisualizerTargetStateNotification state)
		{
			ToolWindowSession[] sessions;
			lock (openSessions)
				sessions = openSessions.ToArray();
			foreach (ToolWindowSession session in sessions)
				session.NotifyTarget(state);
		}
	}
}
