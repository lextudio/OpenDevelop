// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Debugger.AddIn.Service.Dap;
using Debugger.AddIn.Visualizers.ImageVisualizer;
using Debugger.AddIn.Visualizers.JsonVisualizer;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;

namespace Debugger.AddIn.Visualizers
{
	/// <summary>Offers the JSON visualizer for a string that holds a JSON object or array.</summary>
	public class JsonVisualizerDescriptor : IVisualizerDescriptor
	{
		public bool IsVisualizerAvailable(string typeName, string value, bool hasChildren)
			=> !hasChildren && typeName == "string" && JsonVisualizerWindow.IsJson(CSharpLiteral.Unquote(value));

		public IVisualizerCommand CreateVisualizerCommand(string valueName, string typeName, string value, Func<Task<IEnumerable<DapVariableInfo>>> getChildren)
			=> new JsonVisualizerCommand(valueName, typeName, value, getChildren);
	}

	public class JsonVisualizerCommand : ExpressionVisualizerCommand
	{
		public JsonVisualizerCommand(string valueName, string typeName, string value, Func<Task<IEnumerable<DapVariableInfo>>> getChildren)
			: base(valueName, typeName, value, getChildren)
		{
		}

		public override string ToString() => StringParser.Parse("${res:Debugger.Visualizer.Json}");

		public override void Execute() => new JsonVisualizerWindow(ValueName, CSharpLiteral.Unquote(Value).Trim()).ShowDialog();
	}

	/// <summary>Offers the image visualizer for a byte array.</summary>
	public class ImageVisualizerDescriptor : IVisualizerDescriptor
	{
		public bool IsVisualizerAvailable(string typeName, string value, bool hasChildren)
			=> typeName == "byte[]" && !string.IsNullOrEmpty(value) && value != "null";

		public IVisualizerCommand CreateVisualizerCommand(string valueName, string typeName, string value, Func<Task<IEnumerable<DapVariableInfo>>> getChildren)
			=> new ImageVisualizerCommand(valueName, typeName, value, getChildren);
	}

	public class ImageVisualizerCommand : ExpressionVisualizerCommand
	{
		public ImageVisualizerCommand(string valueName, string typeName, string value, Func<Task<IEnumerable<DapVariableInfo>>> getChildren)
			: base(valueName, typeName, value, getChildren)
		{
		}

		public override string ToString() => StringParser.Parse("${res:Debugger.Visualizer.Image}");

		/// <summary>The expression that brings the array's bytes over, as base64 text.</summary>
		internal static string BytesExpression(string expression) => "System.Convert.ToBase64String(" + expression + ")";

		public override async void Execute()
		{
			byte[] bytes = null;
			string error = null;
			try {
				var result = await ICSharpCode.SharpDevelop.Services.WindowsDebugger.EvaluateAsync(BytesExpression(ValueName)).ConfigureAwait(true);
				bytes = result.Failed ? null : Convert.FromBase64String(CSharpLiteral.Unquote(result.Value));
				if (result.Failed)
					error = result.Value;
			} catch (Exception ex) when (ex is FormatException or InvalidOperationException or DapEvaluationException) {
				error = ex.Message;
			}
			new ImageVisualizerWindow(ValueName, bytes, error).ShowDialog();
		}
	}
}
