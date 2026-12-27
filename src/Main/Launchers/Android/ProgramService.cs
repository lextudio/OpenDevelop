using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;

[assembly: UsesPermission(Android.Manifest.Permission.ForegroundService)]
[assembly: UsesPermission("android.permission.FOREGROUND_SERVICE_SPECIAL_USE")]

namespace OpenDevelop.Launchers.Android;

/// <summary>The process that runs one program the user has built, and ends with it.</summary>
[Service(Name = "com.lextudio.opendevelop.ProgramService", Process = ":program", Exported = false, ForegroundServiceType = ForegroundService.TypeSpecialUse)]
[Property("android.app.PROPERTY_SPECIAL_USE_FGS_SUBTYPE", Value = "Runs the program that the user has started in the IDE, such as a web server whose page is open in a browser")]
public sealed class ProgramService : WorkerService
{
	static readonly ManualResetEventSlim isInForeground = new();

	protected override void Work()
		=> IdeFiles.Method<Action<string, Action<string>, Action<bool>, Action, Action>>("Android.Ide.ProgramHost", "Run")(IdeFiles.Folder, StayAwake, ProgramActivity.Open, ProgramActivity.Leave, ProgramActivity.Close);

	internal static void Start(Context context) => Start(context, typeof(ProgramService));

	/// <summary>Android freezes an application a minute after the user has gone to another one, such as the browser with the program's page. It lets
	/// one go on that shows a notification; until the program ends, that covers this process and the IDE's, which reads what the program writes.</summary>
	static void StayAwake(string program)
	{
		Context context = global::Android.App.Application.Context;
		IdeService.KeepIdeAwake(context);
		try {
			context.StartForegroundService(new Intent(context, typeof(ProgramService)).PutExtra("program", program));
			// Before the program begins: at a breakpoint this process would not answer Android in time.
			isInForeground.Wait(TimeSpan.FromSeconds(5));
		} catch (Java.Lang.IllegalStateException ex) {
			// Another application is already in front.
			Console.WriteLine("[program] may be frozen: " + ex.Message);
		}
	}

	public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
	{
		const string channel = "programs";
		var manager = (NotificationManager)GetSystemService(NotificationService)!;
		manager.CreateNotificationChannel(new NotificationChannel(channel, "Programs", NotificationImportance.Low));
		var openIde = PendingIntent.GetActivity(this, 0, PackageManager!.GetLaunchIntentForPackage(PackageName!), PendingIntentFlags.Immutable);
		var notification = new Notification.Builder(this, channel).SetSmallIcon(global::Android.Resource.Drawable.IcMediaPlay)
			.SetContentTitle(intent?.GetStringExtra("program")).SetContentIntent(openIde).SetOngoing(true).Build();
		if (OperatingSystem.IsAndroidVersionAtLeast(34))
			StartForeground(1, notification, ForegroundService.TypeSpecialUse);
		else
			StartForeground(1, notification);
		isInForeground.Set();
		return StartCommandResult.NotSticky;
	}
}
