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
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Dom;

namespace ICSharpCode.SharpDevelop.Project
{
	public enum SolutionFormatVersion
	{
		VS2005 = 9,
		VS2008 = 10,
		VS2010 = 11,
		VS2012 = 12
	}
	
	/// <summary>
	/// Represents a solution.
	/// </summary>
	/// <remarks>
	/// This interface is thread-safe for read-access. Background threads may read from ISolution
	/// even while the main thread is modifying the solution.
	/// However, only the main thread is allowed to modify the solution.
	/// </remarks>
	public interface ISolution : ISolutionFolder, ICanBeDirty, IConfigurable, IDisposable
	{
		// MSBuildProjectCollection used to live here. It is an MSBuild type on the interface every
		// consumer of a solution sees, while only MSBuild evaluation itself ever needed it - see
		// IMSBuildSolution, which now carries it.

		/// <summary>
		/// Gets the full path of the .sln file.
		/// </summary>
		FileName FileName { get; }
		
		/// <summary>
		/// Gets the .slnf this solution was opened from, or null when it was opened directly.
		/// </summary>
		FileName FilterFileName { get; }

		/// <summary>Writes a Visual Studio solution filter that names this solution and the projects
		/// that are currently loaded.</summary>
		void SaveSolutionFilter(FileName filterFileName);

		event EventHandler FileNameChanged;
		
		/// <summary>
		/// Gets the full path of the directory containing the .sln file.
		/// </summary>
		DirectoryName Directory { get; }
		
		/// <summary>
		/// Gets/Sets the startup project.
		/// </summary>
		IProject StartupProject { get; set; }
		
		event EventHandler StartupProjectChanged;
		
		/// <summary>
		/// True when several startup projects are configured (Visual Studio "Multiple startup projects").
		/// Setting <see cref="StartupProject"/> switches back to a single startup project.
		/// </summary>
		bool HasMultipleStartupProjects { get; }

		/// <summary>
		/// The projects started by F5. With a single startup project this is one <see cref="StartupAction.Start"/> entry
		/// for <see cref="StartupProject"/> (or empty when there is none).
		/// </summary>
		IReadOnlyList<StartupEntry> StartupEntries { get; }

		/// <summary>Configures multiple startup projects; raises <see cref="StartupProjectChanged"/>.</summary>
		void SetStartupEntries(IEnumerable<StartupEntry> entries);

		/// <summary>
		/// Gets all projects in the solution.
		/// </summary>
		IModelCollection<IProject> Projects { get; }
		
		/// <summary>
		/// Gets whether the user unloaded this project, or a solution filter excluded it. The state is
		/// per user and per solution: it lives in the solution's preferences (the .suo equivalent),
		/// never in the .sln/.slnx file.
		/// </summary>
		bool IsProjectUnloaded(FileName projectFile);

		/// <summary>
		/// Records (or clears) the unloaded state for a project file path. Does not load or unload
		/// anything by itself - <see cref="IProjectService.UnloadProject"/> /
		/// <see cref="IProjectService.ReloadProject"/> change the model and then save preferences.
		/// </summary>
		void SetProjectUnloaded(FileName projectFile, bool unloaded);

		/// <summary>
		/// Gets all items in the solution; including those nested within solution folders.
		/// </summary>
		/// <remarks>
		/// The enumerator performs a pre-order walk of the solution folder tree.
		/// </remarks>
		IEnumerable<ISolutionItem> AllItems { get; }
		
		/// <summary>
		/// Gets the list of global sections.
		/// These can be used to store additional data within the solution file.
		/// </summary>
		IMutableModelCollection<SolutionSection> GlobalSections { get; }
		
		/// <summary>
		/// Finds the item with the specified <see cref="ISolutionItem.IdGuid"/>;
		/// or returns null if no such item exists.
		/// </summary>
		ISolutionItem GetItemByGuid(Guid guid);
		
		/// <summary>
		/// Gets a container that can be used to store data about the solution.
		/// This data is stored in SharpDevelop's config directory, not directly with the .sln file.
		/// </summary>
		Properties Preferences { get; }
		
		/// <summary>
		/// Gets a container that can be used to store data about the solution.
		/// This data is stored along with .sln file as .sln.sdsettings.
		/// </summary>
		Properties SDSettings { get; }
		
		/// <summary>
		/// This event is raised by <see cref="SavePreferences"/> immediately before the preferences are saved to disk.
		/// It can be used to set additional data on the preferences at the last moment.
		/// </summary>
		event EventHandler PreferencesSaving;
		
		/// <summary>
		/// Saves the preferences for this solution.
		/// </summary>
		void SavePreferences();
		
		/// <summary>
		/// Gets whether the solution is read-only.
		/// </summary>
		bool IsReadOnly { get; }
		
		/// <summary>
		/// Saves the solution.
		/// 
		/// This method will not save the project files. Use <see cref="ProjectService.SaveSolution"/> instead to save the solution
		/// and all open projects.
		/// </summary>
		void Save();
	}
}
