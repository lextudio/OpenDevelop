using System;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.UnitTesting
{
	public class MtpTestFramework : ITestFramework
	{
		public bool IsTestProject(IProject project)
		{
			if (project is not MSBuildBasedProject msbuildProject)
				return false;

			return string.Equals(msbuildProject.GetEvaluatedProperty("IsTestProject"), "true", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(msbuildProject.GetEvaluatedProperty("IsTestingPlatformApplication"), "true", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>Whether the project is made for VSTest, which this add-in cannot run: see <see cref="IsVsTestProject"/>.</summary>
		internal static bool UsesVsTest(IProject project)
			=> project is MSBuildBasedProject msbuildProject && IsVsTestProject(msbuildProject.GetEvaluatedProperty);

		/// <summary>
		/// A test project that is no Microsoft.Testing.Platform application. The packages decide that (the platform's own
		/// targets, or an adapter's for EnableMSTestRunner and EnableNUnitRunner), so nothing can be said before a restore:
		/// RestoreSuccess comes from the nuget.g.props file that the restore writes.
		/// </summary>
		internal static bool IsVsTestProject(Func<string, string> getProperty)
		{
			bool IsTrue(string name) => string.Equals(getProperty(name), "true", StringComparison.OrdinalIgnoreCase);
			return IsTrue("IsTestProject") && !IsTrue("IsTestingPlatformApplication") && IsTrue("RestoreSuccess");
		}

		public ITestProject CreateTestProject(ITestSolution parentSolution, IProject project)
		{
			return new MtpTestProject(project);
		}
	}
}
