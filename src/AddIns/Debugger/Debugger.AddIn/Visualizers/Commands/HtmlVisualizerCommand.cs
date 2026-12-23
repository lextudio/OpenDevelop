// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using Debugger.AddIn.Service.Dap;
using Debugger.AddIn.Visualizers.TextVisualizer;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;

namespace Debugger.AddIn.Visualizers
{
	/// <summary>Offers the HTML visualizer for a string that starts as an HTML page or fragment does.</summary>
	public partial class HtmlVisualizerDescriptor : IVisualizerDescriptor
	{
		public bool IsVisualizerAvailable(string typeName, string value, bool hasChildren)
			=> !hasChildren && typeName == "string" && IsHtml(CSharpLiteral.Unquote(value));

		public IVisualizerCommand CreateVisualizerCommand(string valueName, string typeName, string value, Func<Task<IEnumerable<DapVariableInfo>>> getChildren)
			=> new HtmlVisualizerCommand(valueName, typeName, value, getChildren);

		/// <summary>Whether the text begins with an HTML doctype or element, after white space and comments.</summary>
		public static bool IsHtml(string text) => text != null && HtmlStart().IsMatch(text);

		// Atomic: a comment ends at its first "-->", or many of them could be grouped in 2^n ways before the text is found not to match
		[GeneratedRegex(@"\A(?>\s+|<!--.*?-->)*<(?:!doctype\s+html|html|head|body|title|meta|link|style|script|main|header|footer|nav|section|article|aside|div|span|p|h[1-6]|ul|ol|li|dl|table|thead|tbody|tr|t[dh]|form|label|input|button|select|textarea|a|b|i|u|em|strong|small|code|pre|blockquote|br|hr|img|svg|figure|video|audio|iframe)(?=[\s/>])",
			RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
		private static partial Regex HtmlStart();
	}

	/// <summary>Shows the HTML's text, from where the page can be opened in the browser: the IDE has no browser of its own.</summary>
	public class HtmlVisualizerCommand : ExpressionVisualizerCommand
	{
		public HtmlVisualizerCommand(string valueName, string typeName, string value, Func<Task<IEnumerable<DapVariableInfo>>> getChildren)
			: base(valueName, typeName, value, getChildren)
		{
		}

		public override string ToString() => StringParser.Parse("${res:Debugger.Visualizer.Html}");

		public override void Execute() => new TextVisualizerWindow(ValueName, CSharpLiteral.Unquote(Value), ".html", canOpenInBrowser: true).ShowDialog();
	}
}
