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
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.XmlEditor
{
	/// <summary>XML &gt; Hide XPath Results: removes the XPath query's highlighting from every open editor.</summary>
	[Contribution]
	public sealed class RemoveXPathHighlightingCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ICSharpCode.XmlEditor.HideXPathResults}") {
			Placements = [XmlEditorExtension.XmlMenu],
			Order = 70,
			SeparatorBefore = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> XmlEditorExtension.OnMainThread(() => RemoveXPathNodeTextMarkers(SD.Workbench));

		public static void RemoveXPathNodeTextMarkers(IWorkbench workbench)
		{
			foreach (IViewContent view in workbench.ViewContentCollection) {
				ITextEditor textEditor = view.GetService<ITextEditor>();
				if (textEditor != null) {
					XPathNodeTextMarker.RemoveMarkers(textEditor);
				}
			}
		}
	}

	/// <summary>The same command in Edit &gt; Format, shown while an XML document is active.</summary>
	[Contribution]
	public sealed class FormatMenuRemoveXPathHighlightingCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ICSharpCode.XmlEditor.HideXPathResults}") {
			Placements = [CommandPlacement.KnownPlacements.EditFormatMenu],
			VisibleWhen = XmlEditorExtension.XmlActive,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> XmlEditorExtension.OnMainThread(() => RemoveXPathHighlightingCommand.RemoveXPathNodeTextMarkers(SD.Workbench));
	}
}
