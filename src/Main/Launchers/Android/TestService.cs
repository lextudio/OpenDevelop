using Android.App;

namespace OpenDevelop.Launchers.Android;

/// <summary>The process that finds or runs the unit tests of one project for the IDE, and ends with it. So a program of the user can run meanwhile.</summary>
[Service(Name = "com.lextudio.opendevelop.TestService", Process = ":tests", Exported = false)]
public sealed class TestService : WorkerService
{
	protected override void Work() => IdeFiles.Method<Action<string>>("Android.Ide.TestHost", "Run")(IdeFiles.Folder);
}
