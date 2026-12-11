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
using System.Windows.Controls;
using ICSharpCode.SharpDevelop;

using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.XmlEditor
{
	/// <summary>XPath queries on the active XML document.</summary>
	[Contribution]
	public sealed class XPathQueryPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration => new("${res:ICSharpCode.XmlEditor.XPathQueryPad.Title}") {
			Placement = ToolWindowPlacement.Bottom,
			Icon = "PadIcons.XPathQuery",
			Category = "Tools",
			AllowAutoCreation = false,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => new XPathQueryPadContent(), cancellationToken);
	}

	/// <summary>The query control, which follows the active document and keeps its queries in the user's settings.</summary>
	sealed class XPathQueryPadContent : Border, IDisposable
	{
		public const string XPathQueryControlProperties = "XPathQueryControl.Options";

		readonly XPathQueryControl xpathQueryControl = new XPathQueryControl();
		readonly IDisposable workbenchContextSubscription;
		bool disposed;

		public XPathQueryPadContent()
		{
			Child = xpathQueryControl;
			workbenchContextSubscription = MessageBus<WorkbenchContextChangedEventArgs>.Subscribe((source, e) => xpathQueryControl.ActiveWindowChanged());
			xpathQueryControl.SetMemento(SD.PropertyService.NestedProperties(XPathQueryControlProperties));
		}

		public void Dispose()
		{
			if (disposed)
				return;
			disposed = true;
			workbenchContextSubscription.Dispose();
			SD.PropertyService.SetNestedProperties(XPathQueryControlProperties, xpathQueryControl.CreateMemento());
		}
	}
}
