using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using LibreWPF.Hosting;

namespace OpenDevelop.Launchers.Android;

/// <summary>The screen of a WPF program the user has built, in the process of <see cref="ProgramService"/>.</summary>
[Activity(Name = "com.lextudio.opendevelop.ProgramActivity", Process = ":program", Exported = false, Theme = "@style/LibreWpfTheme",
	TaskAffinity = "com.lextudio.opendevelop.program", LaunchMode = LaunchMode.SingleTask, AutoRemoveFromRecents = true,
	ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.Density | ConfigChanges.UiMode | ConfigChanges.FontScale)]
internal sealed class ProgramActivity : LibreWpfSurfaceActivity
{
	static ProgramActivity? current;

	/// <summary>Whether this is the process that runs a program, not the IDE.</summary>
	public static bool IsProgram { get; private set; }

	protected override void OnCreate(Bundle? savedInstanceState)
	{
		IsProgram = true;
		current = this;
		base.OnCreate(savedInstanceState);
	}

	internal static System.Windows.Application CreateApplication() => IdeFiles.Method<Func<System.Windows.Application>>("Android.Ide.ProgramHost", "CreateApplication")();

	/// <summary>Shows the program's screen in front of the IDE.</summary>
	internal static void Open()
	{
		Context context = global::Android.App.Application.Context;
		context.StartActivity(new Intent(context, typeof(ProgramActivity)).AddFlags(ActivityFlags.NewTask));
	}

	/// <summary>Takes the screen away before the process ends: Android would start it again.</summary>
	internal static void Close()
	{
		if (current is not { } activity)
			return;
		using var closed = new ManualResetEventSlim();
		activity.RunOnUiThread(() => {
			if (!activity.IsFinishing)
				activity.FinishAndRemoveTask();
			closed.Set();
		});
		closed.Wait(1000);
	}
}
