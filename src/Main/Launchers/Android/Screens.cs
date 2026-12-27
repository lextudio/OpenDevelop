using Android.App;
using Android.Content;

namespace OpenDevelop.Launchers.Android;

/// <summary>The two screens of the application, of which Android shows one: the IDE's and that of a WPF program. Called in the IDE's process.</summary>
static class Screens
{
	/// <summary>Shows the IDE again when a program covers it.</summary>
	/// <returns>Whether there is a program with a screen.</returns>
	public static bool ShowIde()
	{
		if (TaskOf(typeof(ProgramActivity)) == null)
			return false;
		TaskOf(typeof(LibreWPF.Hosting.LibreWpfActivity))?.MoveToFront();
		return true;
	}

	/// <summary>Shows the program again, if it has a screen.</summary>
	public static void ShowProgram() => TaskOf(typeof(ProgramActivity))?.MoveToFront();

	/// <summary>Takes the program's screen away before its process is ended: Android would start it again.</summary>
	public static void CloseProgram() => TaskOf(typeof(ProgramActivity))?.FinishAndRemoveTask();

	static ActivityManager.AppTask? TaskOf(Type activity)
	{
		Context context = global::Android.App.Application.Context;
		string name = Java.Lang.Class.FromType(activity).Name;
		return ((ActivityManager)context.GetSystemService(Context.ActivityService)!).AppTasks?
			.FirstOrDefault(task => task.TaskInfo?.BaseActivity?.ClassName == name);
	}
}
