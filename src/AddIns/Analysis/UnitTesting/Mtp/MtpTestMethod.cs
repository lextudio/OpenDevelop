using System;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using System.Windows.Input;
using OpenDevelop.Extensibility;

namespace ICSharpCode.UnitTesting.Mtp
{
	class MtpTestMethod : TestBase
	{
		readonly ITestProject project;
		MtpTestNode node;

		public MtpTestMethod(ITestProject project, MtpTestNode node, string targetFramework)
		{
			this.project = project;
			this.node = node;
			TargetFramework = targetFramework;
		}

		public string TargetFramework { get; }

		public override ITestProject ParentProject {
			get { return project; }
		}

		public override string DisplayName {
			get { return node.DisplayName; }
		}

		public string Uid {
			get { return node.Uid; }
		}

		public MtpTestNode Node {
			get { return node; }
		}

		public void UpdateNode(MtpTestNode discoveredNode)
		{
			node = discoveredNode ?? throw new ArgumentNullException(nameof(discoveredNode));
		}

		// Used to build a filter argument (MtpTestProject.GetFilterArguments) for a one-off debug launch of the built test
		// exe (MtpTestDebugger) - MTP has no separate "fully qualified name" concept the way
		// TestCase.FullyQualifiedName did, so reconstruct the closest equivalent from location.*.
		public string FullyQualifiedName {
			get {
				var type = node.LocationType;
				var method = node.LocationMethodName;
				return !string.IsNullOrEmpty(type) && !string.IsNullOrEmpty(method)
					? type + "." + method
					// NUnit before version 6 has the class beside the name of the test.
					: node.DeclaringType is { } owner && !DisplayName.StartsWith(owner + ".", StringComparison.Ordinal) ? owner + "." + DisplayName : DisplayName;
			}
		}

		public IProject Project {
			get { return ((MtpTestProject)project).Project; }
		}
		
		public override ICommand GoToDefinition {
			get { return new MtpGoToDefinitionCommand(node, Project); }
		}

		// TestBase.Result's setter is `protected`, so MtpTestProject (a sibling subclass, not a
		// base/derived relation to this one) can't assign it directly - expose a public setter
		// for MtpTestProject.UpdateTestResult to apply a completed run's outcome.
		public void SetResult(TestResultType resultType)
		{
			AddInLog.Log.Debug($"[StreamDiag] MtpTestMethod.SetResult instance={GetHashCode()} name={DisplayName} {Result} -> {resultType} thread={Environment.CurrentManagedThreadId} t={DateTime.UtcNow:HH:mm:ss.fff}");
			Result = resultType;
		}

		/// <summary>How long the most recent run of this test took, or <see langword="null"/> if
		/// never run or not reported. Set by <see cref="MtpTestProject.UpdateTestResult"/>.</summary>
		public TimeSpan? Duration { get; private set; }

		public void SetDuration(TimeSpan? duration)
		{
			Duration = duration;
		}
	}
}
