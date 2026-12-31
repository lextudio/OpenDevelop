using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility.DebuggerVisualizers;

namespace Debugger.AddIn.Visualizers
{
	/// <summary>An extension's debugger visualizer (DebuggerVisualizerProvider), offered for values of its target types.</summary>
	public sealed class ExtensionVisualizerDescriptor : IVisualizerDescriptor
	{
		readonly ExtensionDebuggerVisualizer visualizer;

		public ExtensionVisualizerDescriptor(ExtensionDebuggerVisualizer visualizer)
		{
			this.visualizer = visualizer ?? throw new ArgumentNullException(nameof(visualizer));
		}

		public bool IsVisualizerAvailable(string typeName, string value, bool hasChildren) => visualizer.AppliesTo(typeName);

		public IVisualizerCommand CreateVisualizerCommand(string valueName, string typeName, string value, Func<Task<IEnumerable<DapVariableInfo>>> getChildren)
			=> new ExtensionVisualizerCommand(visualizer, valueName, typeName, value, getChildren);
	}

	public sealed class ExtensionVisualizerCommand : ExpressionVisualizerCommand
	{
		readonly ExtensionDebuggerVisualizer visualizer;

		public ExtensionVisualizerCommand(ExtensionDebuggerVisualizer visualizer, string valueName, string typeName, string value, Func<Task<IEnumerable<DapVariableInfo>>> getChildren)
			: base(valueName, typeName, value, getChildren)
		{
			this.visualizer = visualizer;
		}

		public override string ToString() => visualizer.DisplayName;

		public override async void Execute()
		{
			Func<string, Task<DapEvaluateResult>> evaluate = expression => ICSharpCode.SharpDevelop.Services.WindowsDebugger.EvaluateAsync(expression);
			// A visualizer with an object source reaches it in the program being debugged while its window is open.
			IVisualizerObjectSourceChannel objectSource = visualizer.ObjectSourceTypeName is { } sourceType
				? new EvaluatorObjectSourceChannel(EvaluatorObjectSourceChannel.DefaultAgentPath, visualizer.ObjectSourceAssemblyPath, sourceType, ValueName, TypeName, evaluate)
				: null;
			try {
				// The value's runtime type's module (VS's TargetTypeModuleName/Version), asked of the debugger; null when it cannot tell.
				string moduleName = VisualizerTargetModule.ReadString(await VisualizerTargetModule.TryEvaluateAsync(evaluate, VisualizerTargetModule.NameExpression(ValueName)));
				string moduleVersion = VisualizerTargetModule.ReadString(await VisualizerTargetModule.TryEvaluateAsync(evaluate, VisualizerTargetModule.VersionExpression(ValueName)));
				visualizer.Show(new VisualizerTarget(ValueName, TypeName, Value) {
					TargetTypeModuleName = moduleName,
					TargetTypeModuleVersion = Version.TryParse(moduleVersion, out Version version) ? version : null,
				}, objectSource);
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex, ICSharpCode.Core.StringParser.Format("${res:Debugger.Visualizer.OpenFailed}", visualizer.DisplayName));
			}
		}
	}

	/// <summary>The debugger expressions that name the module and version of a visualized value's runtime type.</summary>
	public static class VisualizerTargetModule
	{
		public static string NameExpression(string expression) => "(" + expression + ").GetType().Module.Name";

		public static string VersionExpression(string expression) => "(" + expression + ").GetType().Assembly.GetName().Version.ToString()";

		/// <summary>The evaluated value's text, or null when evaluation threw.</summary>
		public static async Task<string> TryEvaluateAsync(Func<string, Task<DapEvaluateResult>> evaluate, string expression)
		{
			try {
				return (await evaluate(expression).ConfigureAwait(true))?.Value;
			} catch (Exception) {
				return null;
			}
		}

		/// <summary>An evaluated string without its quotes; null for null, an error or anything that is not a string literal.</summary>
		public static string ReadString(string value)
		{
			string text = value?.Trim();
			if (text == null || text.Length < 2 || text[0] != '"' || text[text.Length - 1] != '"')
				return null;
			text = text.Substring(1, text.Length - 2);
			return text.Length == 0 ? null : text;
		}
	}
}
