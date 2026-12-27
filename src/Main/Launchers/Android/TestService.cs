using Android.App;
using Android.OS;

namespace OpenDevelop.Launchers.Android;

/// <summary>The process that finds or runs the unit tests of one project for the IDE, and ends with it. So a program of the user can run meanwhile.</summary>
[Service(Name = "com.lextudio.opendevelop.TestService", Process = ":tests", Exported = false)]
public sealed class TestService : WorkerService
{
	/// <summary>Used on the main thread.</summary>
	static bool isStarted;

	protected override void Work() => IdeFiles.Method<Action<string>>("Android.Ide.TestHost", "Run")(IdeFiles.Folder);

	/// <summary>Starts the process, unless it runs.</summary>
	internal static void Start() => new Handler(Looper.MainLooper!).Post(() => {
		if (isStarted)
			return;
		isStarted = true;
		Start(global::Android.App.Application.Context, typeof(TestService), () => isStarted = false);
	});
}
