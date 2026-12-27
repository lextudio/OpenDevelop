using Android.App;
using Android.Content;

namespace OpenDevelop.Launchers.Android;

/// <summary>The process that runs the packed SDK's MSBuild.</summary>
[Service(Name = "com.lextudio.opendevelop.BuildService", Process = ":build", Exported = false)]
public sealed class BuildService : WorkerService
{
	protected override void Work()
	{
		IdeFiles.Method<Action<string>>("Android.Ide.PackageSignatures", "Prepare")(IdeFiles.Folder);
		IdeFiles.Method<Action<string>>("Ide.BuildHost", "Run")(IdeFiles.Folder);
	}

	internal static void Start(Context context) => Start(context, typeof(BuildService));
}
