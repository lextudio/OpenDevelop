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
using System.Threading.Tasks;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Placeholder for a project the user unloaded, or that a solution filter excluded. It keeps
	/// the project's solution entry, name and configuration mapping without evaluating the project
	/// file, so the solution can still be saved with its project entries and configurations intact.
	/// </summary>
	public class UnloadedProject : AbstractProject
	{
		public UnloadedProject(ProjectLoadInformation information) : base(information)
		{
		}

		// An unloaded project takes no part in a build: it must neither compile nor warn that the
		// placeholder cannot build, because Visual Studio silently skips it.
		public override Task<bool> BuildAsync(ProjectBuildOptions options, IBuildFeedbackSink feedbackSink, IProgressMonitor progressMonitor)
			=> Task.FromResult(true);

		public override IEnumerable<IBuildable> GetBuildDependencies(ProjectBuildOptions buildOptions)
			=> Array.Empty<IBuildable>();

		protected override ProjectBehavior GetOrCreateBehavior()
		{
			lock (SyncRoot) {
				if (projectBehavior == null)
					projectBehavior = new DefaultProjectBehavior(this);
				return projectBehavior;
			}
		}

		public override bool HasProjectType(Guid projectTypeGuid)
		{
			// Don't report true for this.TypeGuid
			return false;
		}
	}
}
