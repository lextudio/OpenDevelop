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

	/// <summary>Those that run. An idle process takes about 100 MB, so <see cref="Start"/> is called when there is work.</summary>
	static readonly HashSet<Type> running = [];

	/// <summary>Starts the process of a service, unless it runs.</summary>
	/// <param name="again">Whether it is started again whenever it has ended: Android does so itself, but later each time.</param>
	internal static void Start(Type service, bool again = false)
	{
		lock (running)
			if (!running.Add(service))
				return;
		Context context = global::Android.App.Application.Context;
		context.BindService(new Intent(context, service), new Connection(context, service, again), Bind.AutoCreate | Bind.Important);
	}

	sealed class Connection(Context context, Type service, bool again) : Java.Lang.Object, IServiceConnection
	{
		public void OnServiceConnected(ComponentName? name, IBinder? binder)
		{
		}

		public void OnServiceDisconnected(ComponentName? name)
		{
			context.UnbindService(this);
			lock (running)
				running.Remove(service);
			if (again)
				Start(service, again);
		}
	}
}
