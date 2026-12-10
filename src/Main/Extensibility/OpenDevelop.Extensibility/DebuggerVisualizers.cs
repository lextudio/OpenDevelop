using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.ToolWindows;
using System.Diagnostics.CodeAnalysis;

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
			Targets = Array.ConvertAll(targetTypes, t => new VisualizerTargetType(visualizerDisplayName, t));
		}

		/// <summary>A visualizer for one type, as VS's constructor taking a <see cref="Type"/>.</summary>
		public DebuggerVisualizerProviderConfiguration(string visualizerDisplayName, Type targetType)
			: this(visualizerDisplayName, VisualizerTargetType.NameOf(targetType))
		{
		}

		/// <summary>
		/// A visualizer for several types (VS's constructor taking targets). OpenDevelop shows one entry per visualizer:
		/// the first target's display name names it for every target type.
		/// </summary>
		public DebuggerVisualizerProviderConfiguration(params VisualizerTargetType[] targets)
			: this(First(targets).VisualizerDisplayName, Array.ConvertAll(targets, t => (t ?? throw new ArgumentNullException(nameof(targets))).TargetType))
		{
			Targets = (VisualizerTargetType[])targets.Clone();
		}

		static VisualizerTargetType First(VisualizerTargetType[] targets)
			=> targets is { Length: > 0 } && targets[0] != null ? targets[0] : throw new ArgumentException("A visualizer needs at least one target.", nameof(targets));

		public string VisualizerDisplayName { get; }

		/// <summary>The targets: one per target type, each with the visualizer's display name unless given by the targets constructor.</summary>
		public VisualizerTargetType[] Targets { get; }


		/// <summary>How the visualizer's window opens (VS's Style). OpenDevelop's default stays
		/// <see cref="VisualizerStyle.ToolWindow"/>, a window beside the IDE that does not block debugging.</summary>
		public VisualizerStyle Style { get; init; } = VisualizerStyle.ToolWindow;

		/// <summary>
		/// The object source that runs in the program being debugged and sends the visualizer its data (VS's
		/// VisualizerObjectSourceType); null when the visualizer works from the value's text alone.
		/// </summary>
		public VisualizerObjectSourceType? VisualizerObjectSourceType { get; init; }

		/// <summary>
		/// Type names as the debugger reports them (<c>System.String</c>, <c>string</c>). A name matches a value's type
		/// exactly, or names its generic type: <c>System.Collections.Generic.List</c> matches
		/// <c>System.Collections.Generic.List&lt;int&gt;</c>.
		/// </summary>
		public IReadOnlyList<string> TargetTypes { get; }

		/// <summary>True when <paramref name="typeName"/>, as the debugger reports it, is one of <paramref name="targetTypes"/>.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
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

	/// <summary>A type a visualizer applies to, with the visualizer's display name for it (VS's VisualizerTargetType).</summary>
	public sealed class VisualizerTargetType
	{
		public VisualizerTargetType(string visualizerDisplayName, string targetType)
		{
			VisualizerDisplayName = string.IsNullOrWhiteSpace(visualizerDisplayName) ? throw new ArgumentException("A visualizer needs a display name.", nameof(visualizerDisplayName)) : visualizerDisplayName;
			TargetType = string.IsNullOrWhiteSpace(targetType) ? throw new ArgumentException("A target type name is required.", nameof(targetType)) : targetType;
		}

		public VisualizerTargetType(string visualizerDisplayName, Type targetType)
			: this(visualizerDisplayName, NameOf(targetType))
		{
		}

		public string VisualizerDisplayName { get; }

		/// <summary>The type name as the debugger reports it; a generic type is named without its arguments.</summary>
		public string TargetType { get; }

		/// <summary>
		/// <paramref name="type"/>'s name as the debugger reports it: its full name with nested types joined by '.', and a
		/// generic type without its arity or arguments (<c>System.Collections.Generic.List</c>), which matches every instance.
		/// </summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public static string NameOf(Type type)
		{
			if (type == null)
				throw new ArgumentNullException(nameof(type));
			if (type.IsGenericType)
				type = type.GetGenericTypeDefinition();
			string name = (type.FullName ?? type.Name).Replace('+', '.');
			return System.Text.RegularExpressions.Regex.Replace(name, @"`\d+", string.Empty);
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
	public sealed class VisualizerTarget : IDisposable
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

		/// <summary>
		/// Talks to the visualizer's object source in the program being debugged (VS's ObjectSource); null when the
		/// visualizer names no <see cref="DebuggerVisualizerProviderConfiguration.VisualizerObjectSourceType"/>.
		/// </summary>
		public VisualizerObjectSourceClient? ObjectSource { get; internal set; }

		/// <summary>The expression the user chose to visualize (VS's OriginalVisualizedExpression); the same as <see cref="Name"/>.</summary>
		public string OriginalVisualizedExpression => Name;

		/// <summary>The visualized value's type (VS's TargetTypeFullName); the same as <see cref="TypeName"/>.</summary>
		public string TargetTypeFullName => TypeName;

		/// <summary>
		/// The file name of the module that defines the value's runtime type, such as <c>System.Private.CoreLib.dll</c>
		/// (VS's TargetTypeModuleName); null when the debugger could not tell.
		/// </summary>
		public string? TargetTypeModuleName { get; init; }

		/// <summary>The version of the assembly that defines the value's runtime type (VS's TargetTypeModuleVersion); null when unknown.</summary>
		public Version? TargetTypeModuleVersion { get; init; }

		/// <summary>
		/// Whether <see cref="VisualizerObjectSourceClient.ReplaceTargetObjectAsync"/> can replace the value (VS's
		/// IsTargetReplaceable): true when the visualizer has an object source.
		/// </summary>
		public bool IsTargetReplaceable => ObjectSource != null;

		/// <summary>
		/// Raised when the value becomes available or unavailable, or is updated, for example when the debugger breaks or
		/// resumes (VS's StateChanged). Handlers run one after another.
		/// </summary>
		public event Func<object?, VisualizerTargetStateNotification, Task>? StateChanged;

		/// <summary>Raised when the visualized expression changes (VS's VisualizedExpressionChanged).</summary>
		public event Func<object?, string, Task>? VisualizedExpressionChanged;

		/// <summary>Raised with <see cref="StateChanged"/>, for listeners that only need to know something changed (VS's Changed).</summary>
		public event Func<object?, EventArgs, Task>? Changed;

		/// <summary>Raises <see cref="StateChanged"/> and <see cref="Changed"/> (VS's RaiseStateChangedAsync).</summary>
		public async Task RaiseStateChangedAsync(VisualizerTargetStateNotification notification)
		{
			if (StateChanged is { } stateChanged)
				foreach (Func<object?, VisualizerTargetStateNotification, Task> handler in stateChanged.GetInvocationList())
					await handler(this, notification).ConfigureAwait(false);
			await RaiseChangedAsync().ConfigureAwait(false);
		}

		/// <summary>Raises <see cref="VisualizedExpressionChanged"/> and <see cref="Changed"/> (VS's RaiseVisualizedExpressionChangedAsync).</summary>
		public async Task RaiseVisualizedExpressionChangedAsync(string expression)
		{
			if (VisualizedExpressionChanged is { } expressionChanged)
				foreach (Func<object?, string, Task> handler in expressionChanged.GetInvocationList())
					await handler(this, expression).ConfigureAwait(false);
			await RaiseChangedAsync().ConfigureAwait(false);
		}

		async Task RaiseChangedAsync()
		{
			if (Changed is { } changed)
				foreach (Func<object?, EventArgs, Task> handler in changed.GetInvocationList())
					await handler(this, EventArgs.Empty).ConfigureAwait(false);
		}

		/// <summary>Disconnects <see cref="ObjectSource"/> and drops the event handlers; the visualizer's window owns the rest of the session.</summary>
		public void Dispose()
		{
			ObjectSource = null;
			StateChanged = null;
			VisualizedExpressionChanged = null;
			Changed = null;
		}
	}

	/// <summary>What happened to a visualizer's value (VS's VisualizerTargetStateNotification).</summary>
	public enum VisualizerTargetStateNotification
	{
		/// <summary>The value can be read again, for example because the debugger broke.</summary>
		Available,
		/// <summary>The value cannot be read, for example because the program runs or the debugger stopped.</summary>
		Unavailable,
		/// <summary>The value changed.</summary>
		ValueUpdated,
	}

	/// <summary>
	/// Names a visualizer's object source (VS's VisualizerObjectSourceType): a subclass of
	/// <c>OpenDevelop.DebuggerVisualizers.VisualizerObjectSource</c> in an assembly the extension ships beside its own,
	/// which the debugger loads into the program being debugged.
	/// </summary>
	public sealed class VisualizerObjectSourceType
	{
		/// <param name="type">The object source class; its assembly must ship with the extension.</param>
		public VisualizerObjectSourceType(Type type)
		{
			if (type == null)
				throw new ArgumentNullException(nameof(type));
			Type = type.FullName + ", " + type.Assembly.GetName().Name;
		}

		/// <param name="type">"Namespace.Type, AssemblyName", the assembly shipped beside the extension's.</param>
		public VisualizerObjectSourceType(string type)
		{
			if (string.IsNullOrWhiteSpace(type) || type.IndexOf(',') <= 0 || type.IndexOf(',') == type.Length - 1)
				throw new ArgumentException("An object source type is \"Namespace.Type, AssemblyName\": " + type, nameof(type));
			Type = type;
		}

		/// <summary>"Namespace.Type, AssemblyName".</summary>
		public string Type { get; }
	}

	/// <summary>
	/// The visualizer's side of its object source (VS's VisualizerObjectSourceClient): each call runs the object source
	/// in the program being debugged, which must be stopped. Messages and answers are bytes; the generic overloads carry
	/// JSON (System.Text.Json, where VS uses Newtonsoft.Json).
	/// </summary>
	public class VisualizerObjectSourceClient
	{
		readonly Func<byte[]?, CancellationToken, Task<byte[]>>? transfer;
		readonly Func<byte[], CancellationToken, Task>? replace;

		/// <summary>A client connected to no object source, for tests; its calls throw <see cref="InvalidOperationException"/>.</summary>
		public VisualizerObjectSourceClient()
		{
		}

		internal VisualizerObjectSourceClient(Func<byte[]?, CancellationToken, Task<byte[]>> transfer, Func<byte[], CancellationToken, Task> replace)
		{
			this.transfer = transfer;
			this.replace = replace;
		}

		/// <summary>
		/// The object source's data: what its GetData writes when <paramref name="message"/> is null, otherwise its
		/// TransferData answer to the message.
		/// </summary>
		public virtual async Task<System.Buffers.ReadOnlySequence<byte>?> RequestDataAsync(System.Buffers.ReadOnlySequence<byte>? message, CancellationToken cancellationToken)
		{
			var send = transfer ?? throw NotConnected();
			byte[] answer = await send(message is { } bytes ? System.Buffers.BuffersExtensions.ToArray(bytes) : null, cancellationToken).ConfigureAwait(false);
			return new System.Buffers.ReadOnlySequence<byte>(answer);
		}

		/// <summary>Replaces the visualized object with the one the object source's CreateReplacementObject makes from <paramref name="message"/>.</summary>
		public virtual Task ReplaceTargetObjectAsync(System.Buffers.ReadOnlySequence<byte> message, CancellationToken cancellationToken)
		{
			var send = replace ?? throw NotConnected();
			return send(System.Buffers.BuffersExtensions.ToArray(message), cancellationToken);
		}

		/// <summary>The object source's GetData output, read as JSON.</summary>
		public async Task<TResponse?> RequestDataAsync<TResponse>(System.Text.Json.JsonSerializerOptions? options, CancellationToken cancellationToken)
		{
			System.Buffers.ReadOnlySequence<byte>? answer = await RequestDataAsync(null, cancellationToken).ConfigureAwait(false);
			return Deserialize<TResponse>(answer, options);
		}

		/// <summary>Sends <paramref name="message"/> as JSON and reads the object source's answer as JSON.</summary>
		public async Task<TResponse?> RequestDataAsync<TMessage, TResponse>(TMessage message, System.Text.Json.JsonSerializerOptions? options, CancellationToken cancellationToken)
		{
			var bytes = new System.Buffers.ReadOnlySequence<byte>(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(message, options));
			System.Buffers.ReadOnlySequence<byte>? answer = await RequestDataAsync(bytes, cancellationToken).ConfigureAwait(false);
			return Deserialize<TResponse>(answer, options);
		}

		/// <summary>Replaces the visualized object, sending <paramref name="message"/> as JSON.</summary>
		public Task ReplaceTargetObjectAsync<TMessage>(TMessage message, System.Text.Json.JsonSerializerOptions? options, CancellationToken cancellationToken)
			=> ReplaceTargetObjectAsync(new System.Buffers.ReadOnlySequence<byte>(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(message, options)), cancellationToken);

		static TResponse? Deserialize<TResponse>(System.Buffers.ReadOnlySequence<byte>? answer, System.Text.Json.JsonSerializerOptions? options)
		{
			if (answer is not { } bytes || bytes.IsEmpty)
				return default;
			var reader = new System.Text.Json.Utf8JsonReader(bytes);
			return System.Text.Json.JsonSerializer.Deserialize<TResponse>(ref reader, options);
		}

		static InvalidOperationException NotConnected() => new("This visualizer object source client is not connected to a debugger.");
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
