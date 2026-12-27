using Android.App;
using Android.Content;
using Android.OS;

namespace OpenDevelop.Launchers.Android;

/// <summary>A process of the application that does the work of the package's `dotnet` program (Native/dotnet.c): Android starts no other
/// programs for an application. The code that works is in Ide/.</summary>
public abstract class WorkerService : Service
{
	/// <summary>Works until the process may end; runs on a thread of its own.</summary>
	protected abstract void Work();

	public override void OnCreate()
	{
		base.OnCreate();
		// MSBuild and WPF need more stack than Android gives a thread.
		new Thread(() => {
			try {
				Work();
			} catch (Exception ex) {
				Console.WriteLine($"[{GetType().Name}] {ex}");
			}
			Process.KillProcess(Process.MyPid());
		}, 16 << 20) { IsBackground = true }.Start();
	}

	public override IBinder OnBind(Intent? intent) => new Binder();

	/// <summary>Starts the service's process, and again whenever it has ended: Android does so itself, but later each time.</summary>
	/// <param name="ended">Called instead of starting it again.</param>
	protected static void Start(Context context, Type service, Action? ended = null)
		=> context.BindService(new Intent(context, service), new Connection(context, service, ended), Bind.AutoCreate | Bind.Important);

	sealed class Connection(Context context, Type service, Action? ended) : Java.Lang.Object, IServiceConnection
	{
		public void OnServiceConnected(ComponentName? name, IBinder? binder)
		{
		}

		public void OnServiceDisconnected(ComponentName? name)
		{
			context.UnbindService(this);
			if (ended != null)
				ended();
			else
				Start(context, service);
		}
	}
}
