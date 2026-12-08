using System;
using System.Collections.Generic;
using Debugger.AddIn.Service.Dap;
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

		public IVisualizerCommand CreateVisualizerCommand(string valueName, string typeName, string value, Func<IEnumerable<DapVariableInfo>> getChildren)
			=> new ExtensionVisualizerCommand(visualizer, valueName, typeName, value, getChildren);
	}

	public sealed class ExtensionVisualizerCommand : ExpressionVisualizerCommand
	{
		readonly ExtensionDebuggerVisualizer visualizer;

		public ExtensionVisualizerCommand(ExtensionDebuggerVisualizer visualizer, string valueName, string typeName, string value, Func<IEnumerable<DapVariableInfo>> getChildren)
			: base(valueName, typeName, value, getChildren)
		{
			this.visualizer = visualizer;
		}

		public override string ToString() => visualizer.DisplayName;

		public override void Execute()
		{
			// A visualizer with an object source reaches it in the program being debugged while its window is open.
			IVisualizerObjectSourceChannel objectSource = visualizer.ObjectSourceTypeName is { } sourceType
				? new EvaluatorObjectSourceChannel(EvaluatorObjectSourceChannel.DefaultAgentPath, visualizer.ObjectSourceAssemblyPath, sourceType, ValueName, TypeName,
					expression => ICSharpCode.SharpDevelop.Services.WindowsDebugger.EvaluateAsync(expression))
				: null;
			visualizer.Show(new VisualizerTarget(ValueName, TypeName, Value), objectSource);
		}
	}
}
