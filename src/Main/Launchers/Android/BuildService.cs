using System.IO;
using Android.App;
using Android.Content;

namespace OpenDevelop.Launchers.Android;

/// <summary>The process that runs the packed SDK's MSBuild.</summary>
[Service(Name = "com.lextudio.opendevelop.BuildService", Process = ":build", Exported = false)]
public sealed class BuildService : WorkerService
{
	protected override void Work() => IdeFiles.Method<Action<string>>("Ide.BuildHost", "Run")(IdeFiles.Folder);

	/// <summary>Puts the package's program where the IDE looks for `dotnet` and starts the process.</summary>
	internal static void Start(Context context)
	{
		string link = Path.Combine(IdeFiles.Folder, "dotnet", "dotnet");
		// Every installation has another folder for the package's programs.
		File.Delete(link);
		File.CreateSymbolicLink(link, Path.Combine(context.ApplicationInfo!.NativeLibraryDir!, "libdotnet.so"));
		Start(context, typeof(BuildService));
	}
}
