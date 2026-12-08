using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Extensibility.DebuggerVisualizers
{
	/// <summary>
	/// Describes a <see cref="DebuggerVisualizerProvider"/>; read at build time from an uninitialized instance. Mirrors
	/// VisualStudio.Extensibility's DebuggerVisualizerProviderConfiguration.
	/// </summary>
	public sealed class DebuggerVisualizerProviderConfiguration
	{
		/// <param name="visualizerDisplayName">The text of the visualizer's entry beside a value; may be <c>%Key%</c> or <c>${res:...}</c>.</param>
		/// <param name="targetTypes">The type names the debugger reports for values it applies to (at least one).</param>
		public DebuggerVisualizerProviderConfiguration(string visualizerDisplayName, params string[] targetTypes)
		{
			if (string.IsNullOrWhiteSpace(visualizerDisplayName))
				throw new ArgumentException("A visualizer needs a display name.", nameof(visualizerDisplayName));
			if (targetTypes == null || targetTypes.Length == 0)
				throw new ArgumentException("A visualizer needs at least one target type.", nameof(targetTypes));
			foreach (string type in targetTypes) {
				if (string.IsNullOrWhiteSpace(type) || type.Contains(";"))
					throw new ArgumentException("A target type name must be non-empty and contain no ';': " + type, nameof(targetTypes));
			}
			VisualizerDisplayName = visualizerDisplayName;
			TargetTypes = targetTypes;
		}

		public string VisualizerDisplayName { get; }

		/// <summary>How the visualizer's window opens (VS's Style). OpenDevelop's default stays
		/// <see cref="VisualizerStyle.ToolWindow"/>, a window beside the IDE that does not block debugging.</summary>
		public VisualizerStyle Style { get; init; } = VisualizerStyle.ToolWindow;

		/// <summary>
		/// Type names as the debugger reports them (<c>System.String</c>, <c>string</c>). A name matches a value's type
		/// exactly, or names its generic type: <c>System.Collections.Generic.List</c> matches
		/// <c>System.Collections.Generic.List&lt;int&gt;</c>.
		/// </summary>
		public IReadOnlyList<string> TargetTypes { get; }

		/// <summary>True when <paramref name="typeName"/>, as the debugger reports it, is one of <paramref name="targetTypes"/>.</summary>
		public static bool Matches(IEnumerable<string> targetTypes, string typeName)
		{
			if (targetTypes == null || string.IsNullOrEmpty(typeName))
				return false;
			int generic = typeName.IndexOf('<');
			string definition = generic > 0 ? typeName.Substring(0, generic) : typeName;
			foreach (string target in targetTypes) {
				if (string.Equals(target, typeName, StringComparison.Ordinal) || (generic > 0 && string.Equals(target, definition, StringComparison.Ordinal)))
					return true;
			}
			return false;
		}
	}

	/// <summary>How a visualizer's window opens (VS's VisualizerStyle).</summary>
	public enum VisualizerStyle
	{
		/// <summary>A dialog the user closes before going on.</summary>
		ModalDialog,

		/// <summary>A window beside the IDE.</summary>
		ToolWindow,
	}

	/// <summary>The value a visualizer shows, as the debugger reports it.</summary>
	public sealed class VisualizerTarget
	{
		public VisualizerTarget(string name, string typeName, string value)
		{
			Name = name ?? string.Empty;
			TypeName = typeName ?? string.Empty;
			Value = value ?? string.Empty;
		}

		/// <summary>The expression or variable name.</summary>
		public string Name { get; }

		public string TypeName { get; }

		/// <summary>The value's text.</summary>
		public string Value { get; }
	}

	/// <summary>
	/// A debugger visualizer an extension contributes ([Contribution]): offered beside values of its target types while
	/// debugging; choosing it opens a window with the <see cref="RemoteUserControl"/> it creates. Mirrors
	/// VisualStudio.Extensibility's DebuggerVisualizerProvider.
	/// </summary>
	public abstract class DebuggerVisualizerProvider : ExtensionPart
	{
		public abstract DebuggerVisualizerProviderConfiguration DebuggerVisualizerProviderConfiguration { get; }

		/// <summary>The content of one visualizer window; disposed when the window closes.</summary>
		public abstract Task<RemoteUserControl> CreateVisualizerAsync(VisualizerTarget target, CancellationToken cancellationToken);
	}
}
