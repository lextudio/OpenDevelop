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
using System.IO;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Commands
{
	/// <summary>
	/// Provides tag to string mapping for SharpDevelop. Tags are mapped to strings by several methods
	/// such as registry and resource files.
	/// </summary>
	public class SharpDevelopStringTagProvider : IStringTagProvider
	{
		/// <summary>The version of OpenAvalon.Sdk that new projects get: the one in the bundled WPF template. Null where there is no such template.</summary>
		static readonly Lazy<string> openAvalonVersion = new(() => {
			string project = Path.Combine(AppContext.BaseDirectory, "Templates", "Bundled", "OpenAvalon.wpf-csharp", "OpenAvalonApp1.csproj");
			if (!File.Exists(project))
				return null;
			var sdk = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(project), "OpenAvalon\\.Sdk/([^\"]+)");
			return sdk.Success ? sdk.Groups[1].Value : null;
		});

		string GetCurrentItemPath()
		{
			return SD.Workbench.ActiveViewContent.PrimaryFileName;
		}
		
		string GetCurrentTargetPath()
		{
			if (SD.ProjectService.CurrentProject != null) {
				return SD.ProjectService.CurrentProject.OutputAssemblyFullPath;
			}
			/*if (WorkbenchSingleton.Workbench.ActiveWorkbenchWindow != null) {
				string fileName = WorkbenchSingleton.Workbench.ActiveWorkbenchWindow.ViewContent.FileName;
				return ProjectService.GetOutputAssemblyName(fileName);
			}*/
			return String.Empty;
		}
		
		public string ProvideString(string tag, StringTagPair[] customTags)
		{
			return ProvideString(tag);
		}
		
		public string ProvideString(string tag)
		{
			switch (tag) {
				case "TaskService.Warnings":
					return TaskService.GetCount(TaskType.Warning).ToString();
				case "TaskService.Errors":
					return TaskService.GetCount(TaskType.Error).ToString();
				case "TaskService.Messages":
					return TaskService.GetCount(TaskType.Message).ToString();
				case "TaskService.ErrorCountText":
					return StringParser.FormatCount("MainWindow.Windows.ErrorList.ErrorCount", TaskService.ListedCount(TaskType.Error));
				case "TaskService.WarningCountText":
					return StringParser.FormatCount("MainWindow.Windows.ErrorList.WarningCount", TaskService.ListedCount(TaskType.Warning));
				case "TaskService.MessageCountText":
					return StringParser.FormatCount("MainWindow.Windows.ErrorList.MessageCount", TaskService.ListedCount(TaskType.Message));
				case "OpenAvalonVersion":
					return openAvalonVersion.Value;
				case "CurrentProjectName":
					if (SD.ProjectService.CurrentProject == null)
						return "<no current project>";
					else
						return SD.ProjectService.CurrentProject.Name;
			}
			switch (tag.ToUpperInvariant()) {
				case "ITEMPATH":
					try {
						return GetCurrentItemPath() ?? string.Empty;
					} catch (Exception) {}
					return string.Empty;
				case "ITEMDIR":
					try {
						return Path.GetDirectoryName(GetCurrentItemPath()) ?? string.Empty;
					} catch (Exception) {}
					return string.Empty;
				case "ITEMFILENAME":
					try {
						return Path.GetFileName(GetCurrentItemPath()) ?? string.Empty;
					} catch (Exception) {}
					return string.Empty;
				case "ITEMEXT":
					try {
						return Path.GetExtension(GetCurrentItemPath()) ?? string.Empty;
					} catch (Exception) {}
					return string.Empty;
				case "ITEMNAMENOEXT":
					try {
						return Path.GetFileNameWithoutExtension(GetCurrentItemPath()) ?? string.Empty;
					} catch (Exception) {}
					return string.Empty;
					
				case "CURLINE":
					{
						IPositionable positionable = SD.GetActiveViewContentService<IPositionable>();
						if (positionable != null)
							return positionable.Line.ToString();
						return string.Empty;
					}
				case "CURCOL":
					{
						IPositionable positionable = SD.GetActiveViewContentService<IPositionable>();
						if (positionable != null)
							return positionable.Column.ToString();
						return string.Empty;
					}
				case "CURTEXT":
					{
						ITextEditor editor = SD.GetActiveViewContentService<ITextEditor>();
						if (editor != null) {
							return editor.SelectedText;
						}
						return string.Empty;
					}
				case "TARGETPATH":
					try {
						return GetCurrentTargetPath() ?? string.Empty;
					} catch (Exception) {}
					return string.Empty;
				case "TARGETDIR":
					try {
						return Path.GetDirectoryName(GetCurrentTargetPath()) ?? string.Empty;
					} catch (Exception) {}
					return string.Empty;
				case "TARGETNAME":
					try {
						return Path.GetFileName(GetCurrentTargetPath()) ?? string.Empty;
					} catch (Exception) {}
					return string.Empty;
				case "TARGETEXT":
					try {
						return Path.GetExtension(GetCurrentTargetPath()) ?? string.Empty;
					} catch (Exception) {}
					return string.Empty;
				case "PROJECTDIR":
					if (SD.ProjectService.CurrentProject != null) {
						return SD.ProjectService.CurrentProject.Directory;
					}
					return string.Empty;
				case "PROJECTFILENAME":
					if (SD.ProjectService.CurrentProject != null) {
						try {
							return Path.GetFileName(SD.ProjectService.CurrentProject.FileName);
						} catch (Exception) {}
					}
					return string.Empty;
				case "COMBINEDIR":
				case "SOLUTIONDIR":
					return Path.GetDirectoryName(SD.ProjectService.CurrentSolution.FileName);
				case "SOLUTIONFILENAME":
				case "COMBINEFILENAME":
					try {
						return Path.GetFileName(SD.ProjectService.CurrentSolution.FileName);
					} catch (Exception) {}
					return string.Empty;
				case "SHARPDEVELOPBINPATH":
					return Path.GetDirectoryName(typeof(SharpDevelopStringTagProvider).Assembly.Location);
				case "STARTUPPATH":
					return AppContext.BaseDirectory;
				default:
					return null;
			}
		}
	}

}
