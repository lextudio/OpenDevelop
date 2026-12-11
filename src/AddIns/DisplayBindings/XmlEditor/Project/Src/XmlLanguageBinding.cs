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
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.XmlEditor
{
	public class XmlLanguageBinding : DefaultLanguageBinding
	{
		public XmlLanguageBinding()
		{
			container.AddService(typeof(IFormattingStrategy), new XmlFormattingStrategy());
		}
	}
	
	/// <summary>Folds the elements of an XML document in its text editor.</summary>
	[Contribution]
	public sealed class XmlTextEditorExtension : TextViewExtension
	{
		XmlFoldingManager foldingManager;
		
		public override TextViewExtensionConfiguration TextViewExtensionConfiguration => new(XmlEditorExtension.XmlAndXamlFiles);

		public override void Attach(IServiceProvider textView)
		{
			foldingManager = new XmlFoldingManager((ITextEditor)textView);
			foldingManager.UpdateFolds();
			foldingManager.Start();
		}
		
		public override void Detach()
		{
			foldingManager.Stop();
			foldingManager.Dispose();
		}
	}
}
