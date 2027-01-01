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

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Specifies options when starting a build.
	/// </summary>
	public class BuildOptions
	{
		#region static settings
		public static bool ShowErrorListAfterBuild {
			get {
				return SD.PropertyService.Get("SharpDevelop.ShowErrorListAfterBuild", true);
			}
			set {
				SD.PropertyService.Set("SharpDevelop.ShowErrorListAfterBuild", value);
			}
		}
		
		/// <summary>
		/// Stops a solution build after the first project fails, instead of building the remaining
		/// projects. Modelled on Visual Studio 2026's "Stop solution build after first failure"; the
		/// default (false) keeps the existing behavior of collecting every project's result.
		/// Unlike Visual Studio it does not stop projects that are already building: it only keeps
		/// projects that have not started from starting, so the wait after a failure is bounded by
		/// the slowest project that was in flight (a wave's siblings in the one-process build, the
		/// other workers in the per-project scheduler). The build is reported as failed, not cancelled.
		/// </summary>
		public static bool StopSolutionBuildAfterFirstFailure {
			get {
				return SD.PropertyService.Get("SharpDevelop.StopSolutionBuildAfterFirstFailure", false);
			}
			set {
				SD.PropertyService.Set("SharpDevelop.StopSolutionBuildAfterFirstFailure", value);
			}
		}

		public static int DefaultParallelProjectCount {
			get {
				// One project per core, as Visual Studio's default: each project here is its own
				// `dotnet build` process, mostly waiting on start-up and evaluation, not on the CPU.
				return SD.PropertyService.Get("SharpDevelop.BuildParallelProjectCount", Environment.ProcessorCount);
			}
			set {
				SD.PropertyService.Set("SharpDevelop.BuildParallelProjectCount", value);
			}
		}
		
		public static BuildDetection BuildOnExecute {
			get {
				return SD.PropertyService.Get("SharpDevelop.BuildOnExecute", BuildDetection.RegularBuild);
			}
			set {
				SD.PropertyService.Set("SharpDevelop.BuildOnExecute", value);
			}
		}
		
		public static BuildOutputVerbosity DefaultBuildOutputVerbosity {
			get {
				return SD.PropertyService.Get("SharpDevelop.DefaultBuildOutputVerbosity", BuildOutputVerbosity.Normal);
			}
			set {
				SD.PropertyService.Set("SharpDevelop.DefaultBuildOutputVerbosity", value);
			}
		}
		#endregion
		
		IDictionary<string, string> globalAdditionalProperties = new SortedList<string, string>();
		IDictionary<string, string> projectAdditionalProperties = new SortedList<string, string>();
		
		/// <summary>
		/// Specifies whether dependencies should be built.
		/// </summary>
		public bool BuildDependentProjects { get; set; }
		
		/// <summary>
		/// Specifies the solution configuration used for the build.
		/// </summary>
		public string SolutionConfiguration { get; set; }
		
		/// <summary>
		/// Specifies the solution platform used for the build.
		/// </summary>
		public string SolutionPlatform { get; set; }
		
		/// <summary>
		/// Specifies the number of projects that should be built in parallel.
		/// </summary>
		public int ParallelProjectCount { get; set; }
		
		/// <summary>
		/// Gets/Sets the verbosity of build output.
		/// </summary>
		public BuildOutputVerbosity BuildOutputVerbosity { get; set; }
		
		/// <summary>
		/// Gets/Sets whether to build all projects or only modified ones.
		/// The default is to build all projects.
		/// </summary>
		public BuildDetection BuildDetection { get; set; }
		
		/// <summary>
		/// The user has not asked for this build. When another build runs already, only the caller learns that this one was refused.
		/// </summary>
		internal bool IsStartedByDesigner { get; set; }

		public BuildOptions(BuildTarget target)
		{
			this.projectTarget = target;
			this.TargetForDependencies = target;
			
			this.BuildDependentProjects = true;
			this.ParallelProjectCount = DefaultParallelProjectCount;
			this.BuildOutputVerbosity = DefaultBuildOutputVerbosity;
			this.BuildDetection = BuildDetection.RegularBuild;
		}
		
		readonly BuildTarget projectTarget;
		
		/// <summary>
		/// The target to build for the project being built.
		/// </summary>
		public BuildTarget ProjectTarget {
			get { return projectTarget; }
		}
		
		/// <summary>
		/// The target to build for dependencies of the project being built.
		/// </summary>
		public BuildTarget TargetForDependencies { get; set; }
		
		/// <summary>
		/// Additional properties used for the build, both for the project being built and its dependencies.
		/// </summary>
		public IDictionary<string, string> GlobalAdditionalProperties {
			get { return globalAdditionalProperties; }
		}
		
		/// <summary>
		/// Additional properties used only for the project being built but not for its dependencies.
		/// </summary>
		public IDictionary<string, string> ProjectAdditionalProperties {
			get { return projectAdditionalProperties; }
		}
	}
}
