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
using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Editor.Search
{
	public class SearchFileNode : SearchNode
	{
		public FileName FileName { get; private set; }
		
		public SearchFileNode(FileName fileName, IList<SearchResultNode> resultNodes)
		{
			this.FileName = fileName;
			this.Children = resultNodes;
			this.IsExpanded = true;
		}
		
		protected override object CreateText()
		{
			var (name, place) = DecompiledDocument.Describe(FileName);
			TextBlock textBlock = new TextBlock {
				Inlines = {
					new Bold(new Run(name)),
					new Run(StringParser.Parse(" (${res:MainWindow.Windows.SearchResultPanel.In} ") + place + ")")
				}
			};
			AutomationProperties.SetAutomationId(textBlock, "SearchFileNode");
			return textBlock;
		}
		
		public override void ActivateItem()
		{
			SD.FileService.OpenFile(FileName.Create(FileName));
		}
	}
	
	public class SearchProjectNode : SearchNode
	{
		/// <summary>The <see cref="IProject"/>, or the <see cref="ReadOnlyProject"/> of a decompiled assembly; null for files of neither.</summary>
		public object Project { get; private set; }

		internal static object ProjectOf(FileName fileName) => (object)SD.ProjectService.FindProjectContainingFile(fileName) ?? ReadOnlyProjects.Find(fileName);
		
		public SearchProjectNode(object project, IList<SearchNode> resultNodes)
		{
			this.Project = project;
			this.Children = resultNodes;
			this.IsExpanded = true;
		}
		
		protected override object CreateText()
		{
			string fileName = SD.ResourceService.GetString("MainWindow.Windows.SearchResultPanel.NoProject");
			string directory = null;
			
			if (Project is IProject project) {
				fileName = Path.GetFileNameWithoutExtension(project.FileName);
				directory = Path.GetDirectoryName(project.FileName);
			} else if (Project is ReadOnlyProject readOnly) {
				fileName = readOnly.Name;
				directory = readOnly.DecompiledFrom?.AssemblyFile;
			}
			
			if (directory != null) {
				return new TextBlock {
					Inlines = {
						new Bold(new Run(fileName)),
						new Run(StringParser.Parse(" (${res:MainWindow.Windows.SearchResultPanel.In} ") + directory + ")")
					}
				};
			}
			
			return new TextBlock { Inlines = { new Bold(new Run(fileName)) } };
		}
		
		public override void ActivateItem()
		{
		}
	}
}
