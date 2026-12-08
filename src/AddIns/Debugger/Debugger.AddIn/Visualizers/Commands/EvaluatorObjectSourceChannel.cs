using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop.Extensibility;

namespace Debugger.AddIn.Visualizers
{
	/// <summary>
	/// Reaches an extension visualizer's object source in the program being debugged: each call evaluates, in the current
	/// frame, a reflection call into OpenDevelop.DebuggerVisualizers.ObjectSource's ObjectSourceAgent, which loads the
	/// extension's object source and runs it on the visualized expression. Data crosses as base64 text.
	/// </summary>
	public sealed class EvaluatorObjectSourceChannel : IVisualizerObjectSourceChannel
	{
		/// <summary>The agent's file name, deployed beside Debugger.AddIn.dll.</summary>
		public const string AgentFileName = "OpenDevelop.DebuggerVisualizers.ObjectSource.dll";

		const string AgentType = "OpenDevelop.DebuggerVisualizers.ObjectSourceAgent";

		/// <summary>The agent's ObjectSourceAgent.SlotPrefix.</summary>
		public const string SlotPrefix = "OpenDevelop.DebuggerVisualizers.ObjectSource.";

		readonly string agentPath;
		readonly string sourceAssemblyPath;
		readonly string sourceTypeName;
		readonly string expression;
		readonly string typeName;
		readonly Func<string, Task<DapEvaluateResult>> evaluate;

		/// <param name="sourceAssemblyPath">The object source's assembly; null when the extension does not ship it.</param>
		/// <param name="evaluate">Evaluates an expression in the current frame (the debugger's watch evaluation).</param>
		public EvaluatorObjectSourceChannel(string agentPath, string sourceAssemblyPath, string sourceTypeName, string expression, string typeName, Func<string, Task<DapEvaluateResult>> evaluate)
		{
			this.agentPath = agentPath ?? throw new ArgumentNullException(nameof(agentPath));
			this.sourceAssemblyPath = sourceAssemblyPath;
			this.sourceTypeName = sourceTypeName ?? throw new ArgumentNullException(nameof(sourceTypeName));
			this.expression = expression ?? throw new ArgumentNullException(nameof(expression));
			this.typeName = typeName ?? throw new ArgumentNullException(nameof(typeName));
			this.evaluate = evaluate ?? throw new ArgumentNullException(nameof(evaluate));
		}

		/// <summary>The agent beside this add-in.</summary>
		public static string DefaultAgentPath => Path.Combine(Path.GetDirectoryName(typeof(EvaluatorObjectSourceChannel).Assembly.Location) ?? string.Empty, AgentFileName);

		public async Task<byte[]> TransferAsync(byte[] message, CancellationToken cancellationToken)
		{
			string value = null;
			foreach (string step in TransferExpressions(agentPath, SourceAssemblyPath(), sourceTypeName, expression, message == null ? null : Convert.ToBase64String(message))) {
				cancellationToken.ThrowIfCancellationRequested();
				value = (await evaluate(step).ConfigureAwait(false))?.Value;
			}
			return DecodeResult(value);
		}

		public async Task ReplaceAsync(byte[] message, CancellationToken cancellationToken)
		{
			if (message == null)
				throw new ArgumentNullException(nameof(message));
			string value = null;
			foreach (string step in ReplaceExpressions(agentPath, SourceAssemblyPath(), sourceTypeName, expression, typeName, Convert.ToBase64String(message))) {
				cancellationToken.ThrowIfCancellationRequested();
				value = (await evaluate(step).ConfigureAwait(false))?.Value;
			}
			if (value != null && value.StartsWith("error", StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException("The visualizer's object source failed: " + value);
		}

		string SourceAssemblyPath() => sourceAssemblyPath
			?? throw new FileNotFoundException("The visualizer's object source assembly is not installed with its extension.", sourceTypeName);

		/// <summary>
		/// The expressions, evaluated in order, whose last returns the object source's output for <paramref name="target"/>
		/// as base64 text. The arguments go into the agent's AppDomain data slots first, because some evaluators cannot
		/// build the argument array of a reflection call with parameters.
		/// </summary>
		public static string[] TransferExpressions(string agentPath, string sourceAssemblyPath, string sourceTypeName, string target, string base64Message)
			=> SetSlots(sourceAssemblyPath, sourceTypeName, target, base64Message, "(string)" + Call(agentPath, "TransferPending"));

		/// <summary>The expressions, evaluated in order, whose last assigns <paramref name="target"/> the object source's replacement.</summary>
		public static string[] ReplaceExpressions(string agentPath, string sourceAssemblyPath, string sourceTypeName, string target, string targetTypeName, string base64Message)
			=> SetSlots(sourceAssemblyPath, sourceTypeName, target, base64Message ?? throw new ArgumentNullException(nameof(base64Message)),
				target + " = (" + targetTypeName + ")" + Call(agentPath, "ReplacePending"));

		static string[] SetSlots(string sourceAssemblyPath, string sourceTypeName, string target, string base64Message, string call) => new[] {
			SetSlot("SourceAssembly", Literal(sourceAssemblyPath)),
			SetSlot("SourceType", Literal(sourceTypeName)),
			SetSlot("Target", "(object)(" + target + ")"),
			SetSlot("Message", base64Message == null ? "null" : Literal(base64Message)),
			call,
		};

		static string SetSlot(string slot, string value)
			=> "System.AppDomain.CurrentDomain.SetData(" + Literal(SlotPrefix + slot) + ", " + value + ")";

		static string Call(string agentPath, string method)
			=> "System.Reflection.Assembly.LoadFrom(" + Literal(agentPath) + ").GetType(" + Literal(AgentType) + ").GetMethod(" + Literal(method) + ").Invoke(null, null)";

		/// <summary>A C# verbatim string literal.</summary>
		public static string Literal(string text) => "@\"" + text.Replace("\"", "\"\"") + "\"";

		/// <summary>The bytes of an evaluated base64 string, as the debugger shows it (quoted or not).</summary>
		public static byte[] DecodeResult(string value)
		{
			string text = (value ?? string.Empty).Trim();
			if (text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"')
				text = text.Substring(1, text.Length - 2);
			if (text == "null")
				throw new InvalidOperationException("The visualizer's object source returned nothing.");
			try {
				return Convert.FromBase64String(text);
			} catch (FormatException) {
				// Not our base64: the evaluator reported something else (an exception's text, for one).
				throw new InvalidOperationException("The visualizer's object source failed: " + value);
			}
		}
	}
}
