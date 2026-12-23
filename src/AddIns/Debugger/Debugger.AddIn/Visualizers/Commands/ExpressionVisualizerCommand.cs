// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop.Debugging;

namespace Debugger.AddIn.Visualizers
{
	/// <summary>
	/// Visualizer command bound to a single DAP variable snapshot (name/type/value plus a
	/// lazy children fetcher, mirroring what <see cref="Debugger.AddIn.TreeModel.ValueNode"/> exposes).
	/// </summary>
	public abstract class ExpressionVisualizerCommand : IVisualizerCommand
	{
		public string ValueName { get; private set; }
		public string TypeName { get; private set; }
		public string Value { get; private set; }
		public Func<Task<IEnumerable<DapVariableInfo>>> GetChildren { get; private set; }

		protected ExpressionVisualizerCommand(string valueName, string typeName, string value, Func<Task<IEnumerable<DapVariableInfo>>> getChildren)
		{
			this.ValueName = valueName;
			this.TypeName = typeName;
			this.Value = value;
			this.GetChildren = getChildren;
		}

		public abstract void Execute();
	}
}
