using System.Diagnostics;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace Debugger.AddIn.PackagedApp
{
	/// <summary>
	/// Starts a packaged (MSIX) project, such as a WinUI 3 app, with package identity. A plain process start cannot give it one,
	/// and the app then dies in its first lines (<c>REGDB_E_CLASSNOTREG</c> from the Windows App SDK initializer, or
	/// <c>0x80073D57</c> at its first identity call). Every other project is left to the behaviors behind this one.
	/// See doc/technotes/packaged-winui-launch.md. This is a separate unit like the Android and iOS behaviors beside it, with
	/// only public Base API behind it, so it can move to the WinUI add-in as it is.
	/// </summary>
	public sealed class PackagedAppProjectBehavior : ProjectBehavior
	{
		public override void Start(bool withDebugging) => StartCore(withDebugging, enableHotReload: false);

		// Hot Reload is not offered for a packaged start: the project starts as it does without it.
		public override void StartWithHotReload(bool withDebugging) => StartCore(withDebugging, enableHotReload: true);

		void StartCore(bool withDebugging, bool enableHotReload)
		{
			if (!PackagedAppLaunchAdvisor.IsPackagedProject(Project as MSBuildBasedProject)) {
				if (enableHotReload)
					base.StartWithHotReload(withDebugging);
				else
					base.Start(withDebugging);
				return;
			}
			if (!WorkspaceTrust.Demand(TrustCapability.RunProgram)) {
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.RunProgram));
				return;
			}
			PackagedAppLauncher.TryStart(Project, withDebugging);
		}

		/// <summary>
		/// Some callers ask for the start info instead of starting (the process would be a plain one): a packaged project says
		/// why it cannot be started that way when the machine is not set up for it.
		/// </summary>
		public override ProcessStartInfo CreateStartInfo()
		{
			string message = PackagedAppLaunchAdvisor.GetBlockingMessage(Project as MSBuildBasedProject);
			if (message != null)
				throw new ProjectStartException(message);
			return base.CreateStartInfo();
		}
	}
}
