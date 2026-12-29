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
using System.Linq;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;

namespace SearchAndReplace
{
	/// <summary>
	/// Describes a set of files or a file + selection to search in.
	/// </summary>
	public class SearchLocation
	{
		public SearchTarget Target { get; private set; }
		public string BaseDirectory { get; private set; }
		public string Filter { get; private set; }
		public bool SearchSubdirs { get; private set; }
		public ISegment Selection { get; private set; }
		
		public SearchLocation(SearchTarget target, string baseDirectory, string filter, bool searchSubdirs, ISegment selection)
		{
			this.Target = target;
			this.BaseDirectory = baseDirectory;
			this.Filter = filter ?? "*.*";
			this.SearchSubdirs = searchSubdirs;
			this.Selection = selection;
		}
		
		public bool EqualsWithoutSelection(SearchLocation other)
		{
			return other != null &&
				Target == other.Target &&
				BaseDirectory == other.BaseDirectory &&
				Filter == other.Filter &&
				SearchSubdirs == other.SearchSubdirs;
		}
		
		public virtual IEnumerable<FileName> GenerateFileList()
		{
			List<FileName> files = new List<FileName>();
			
			var fileTypes = new FileTypeFilter(Filter);
			ITextEditor editor;
			switch (Target) {
				case SearchTarget.CurrentDocument:
				case SearchTarget.CurrentSelection:
					// The user picked this file, so its type does not matter.
					editor = SD.GetActiveViewContentService<ITextEditor>();
					if (editor != null)
						return new[] { editor.FileName };
					break;
				case SearchTarget.AllOpenFiles:
					foreach (var vc in SD.Workbench.ViewContentCollection) {
						editor = vc.GetService<ITextEditor>();
						if (editor != null)
							files.Add(editor.FileName);
					}
					break;
				case SearchTarget.WholeProject:
					if (SD.ProjectService.CurrentProject == null)
						break;
					files.AddRange(GetFiles(SD.ProjectService.CurrentProject));
					break;
				case SearchTarget.WholeSolution:
					if (SD.ProjectService.CurrentSolution == null) {
						// An open folder: the files its Folder View shows.
						if (FolderWorkspace.Root is { } root)
							files.AddRange(FolderWorkspace.EnumerateFiles(root).Select(FileName.Create));
						break;
					}
					foreach (var item in SD.ProjectService.CurrentSolution.AllItems.OfType<ISolutionFileItem>())
						files.Add(item.FileName);
					files.AddRange(SD.ProjectService.CurrentSolution.Projects.SelectMany(GetFiles));
					break;
				case SearchTarget.Directory:
					if (!Directory.Exists(BaseDirectory))
						break;
					var options = SearchSubdirs ? DirectorySearchOptions.IncludeSubdirectories : DirectorySearchOptions.None;
					return SD.FileSystem.GetFiles(DirectoryName.Create(BaseDirectory), Filter, options);
				default:
					throw new Exception("Invalid value for FileListType");
			}
			
			return files.Where(f => fileTypes.Matches(f)).Distinct();
		}

		/// <summary>The project's files without those that restore and build write into its obj folder, such as project.assets.json: nobody edits them.</summary>
		static IEnumerable<FileName> GetFiles(IProject project)
		{
			string obj = (project as MSBuildBasedProject)?.GetEvaluatedProperty("BaseIntermediateOutputPath")?.Replace('\\', Path.DirectorySeparatorChar);
			string folder = string.IsNullOrEmpty(obj) ? null : Path.GetFullPath(Path.Combine(project.Directory.ToString(), obj));
			return project.Items.OfType<FileProjectItem>().Select(item => item.FileName)
				.Where(file => folder == null || !FileUtility.IsBaseDirectory(folder, file));
		}
	}
}
