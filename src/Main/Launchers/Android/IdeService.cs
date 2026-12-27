using Android.App;
using Android.Content;
using Android.OS;

namespace OpenDevelop.Launchers.Android;

/// <summary>Does nothing in the IDE's process. While a program is bound to it, Android does not freeze the IDE that the program or a browser covers:
/// its debugger must answer the program, and its terminal reads what that writes.</summary>
[Service(Name = "com.lextudio.opendevelop.IdeService", Exported = false)]
internal sealed class IdeService : Service
{
	/// <summary>Whether a program runs.</summary>
	internal static bool IsInUse { get; private set; }

	public override void OnCreate()
	{
		base.OnCreate();
		IsInUse = true;
		LibreWPF.Hosting.LibreWpfActivity.Current?.WorkWhileCovered();
	}

	public override void OnDestroy()
	{
		IsInUse = false;
		base.OnDestroy();
	}

	public override IBinder OnBind(Intent? intent) => new Binder();

	/// <summary>Called in the program's process, which ends when the IDE's does.</summary>
	internal static void KeepIdeAwake(Context context)
		=> context.BindService(new Intent(context, typeof(IdeService)), new Connection(context), Bind.AutoCreate | Bind.Important);

	sealed class Connection(Context context) : Java.Lang.Object, IServiceConnection
	{
		public void OnServiceConnected(ComponentName? name, IBinder? binder)
		{
		}

		// Otherwise Android would start the IDE's process again.
		public void OnServiceDisconnected(ComponentName? name) => context.UnbindService(this);
	}
}
