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
using System.Collections.ObjectModel;
using System.Linq;
using ICSharpCode.Core;

namespace Debugger.AddIn.Visualizers
{
	/// <summary>
	/// Provides all debugger visualizer Descriptors.
	/// </summary>
	public static class VisualizerDescriptors
	{
		static IList<IVisualizerDescriptor> CreateAllDescriptors()
		{
			// The debugger's own visualizers, then the extensions' (DebuggerVisualizerProvider contributions).
			var descriptors = new List<IVisualizerDescriptor> { new TextVisualizerDescriptor(), new XmlVisualizerDescriptor(), new HtmlVisualizerDescriptor(), new GridVisualizerDescriptor(), new JsonVisualizerDescriptor(), new ImageVisualizerDescriptor() };
			descriptors.AddRange(ICSharpCode.SharpDevelop.Extensibility.ExtensionDebuggerVisualizer.All().Select(v => new ExtensionVisualizerDescriptor(v)));
			return descriptors;
		}
		
		static ReadOnlyCollection<IVisualizerDescriptor> descriptors;
		public static ReadOnlyCollection<IVisualizerDescriptor> GetAllDescriptors()
		{
			if (descriptors == null) {
				descriptors = CreateAllDescriptors().ToList().AsReadOnly();
			}
			return descriptors;
		}
	}
}
