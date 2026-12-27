using Android.App;
using Android.Content;

namespace OpenDevelop.Launchers.Android;

/// <summary>The process that runs one program the user has built, and ends with it.</summary>
[Service(Name = "com.lextudio.opendevelop.ProgramService", Process = ":program", Exported = false)]
public sealed class ProgramService : WorkerService
{
	protected override void Work() => IdeFiles.Method<Action<string, Action<bool>, Action, Action>>("Android.Ide.ProgramHost", "Run")(IdeFiles.Folder, ProgramActivity.Open, ProgramActivity.Leave, ProgramActivity.Close);

	internal static void Start(Context context) => Start(context, typeof(ProgramService));
}
