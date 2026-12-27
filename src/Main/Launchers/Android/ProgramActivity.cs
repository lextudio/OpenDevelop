using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using System.Runtime.Loader;
using System.Windows.Media.ProGPU;
using LibreWPF.Hosting;
using ProGPU.Text;

namespace OpenDevelop.Launchers.Android;

/// <summary>The screen of a WPF program the user has built, in the process of <see cref="ProgramService"/>.</summary>
[Activity(Name = "com.lextudio.opendevelop.ProgramActivity", Process = ":program", Exported = false, Theme = "@style/ProgramTheme",
	TaskAffinity = "com.lextudio.opendevelop.program", LaunchMode = LaunchMode.SingleTask, AutoRemoveFromRecents = true,
	ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.Density | ConfigChanges.UiMode | ConfigChanges.FontScale)]
internal sealed class ProgramActivity : LibreWpfSurfaceActivity
{
	static readonly TimeSpan longestLeave = TimeSpan.FromSeconds(3);
	static ProgramActivity? current;
	/// <summary>OpenAvalon's part of the changes of this screen, which lets the program handle them.</summary>
	static readonly Queue<Action> changes = new();
	static volatile bool isVisible;
	static bool isLeaving, isDebugged;

	/// <summary>Whether this is the process that runs a program, not the IDE.</summary>
	public static bool IsProgram { get; private set; }

	protected override void OnCreate(Bundle? savedInstanceState)
	{
		IsProgram = true;
		current = this;
		IdeService.KeepIdeAwake(global::Android.App.Application.Context);
		base.OnCreate(savedInstanceState);
	}

	protected override void OnStart()
	{
		isVisible = true;
		Change("onStart", base.OnStart);
	}

	protected override void OnResume() => Change("onResume", base.OnResume);

	public override void OnTopResumedActivityChanged(bool isTopResumedActivity) => Change(null, () => base.OnTopResumedActivityChanged(isTopResumedActivity));

	protected override void OnPause() => Change("onPause", base.OnPause);

	protected override void OnStop()
	{
		Change("onStop", base.OnStop);
		isVisible = false;
	}

	/// <summary>
	/// OpenAvalon handles the program's messages inside of these methods. When the program stops at a breakpoint there, Android is not done with the change,
	/// and <see cref="Leave"/> would make the next ones inside of it. So a program that is debugged gets its part in a message of its own.
	/// </summary>
	/// <param name="method">Android's part.</param>
	void Change(string? method, Action change)
	{
		if (!isDebugged) {
			change();
			return;
		}
		if (method != null) {
			nint type = JNIEnv.FindClass("android/app/Activity");
			JNIEnv.CallNonvirtualVoidMethod(Handle, type, JNIEnv.GetMethodID(type, method, "()V"));
			JNIEnv.DeleteGlobalRef(type);
		}
		changes.Enqueue(change);
		PostChanges();
	}

	static void PostChanges() => new Handler(Looper.MainLooper!).Post(() => {
		while (!isLeaving && changes.TryDequeue(out var change))
			change();
	});

	/// <summary>Called by the debugger on a thread that it has stopped, after the IDE was put in front of this screen. Android ends a process that does
	/// not answer the events of its window for five seconds, so the main thread handles them until the screen is gone. When it is the
	/// stopped thread, the program's dispatcher rests.</summary>
	internal static void Leave()
	{
		long start = System.Diagnostics.Stopwatch.GetTimestamp();
		// A screen that was just opened may have the message for it still in the queue.
		bool IsDue() => (isVisible || !Looper.MainLooper!.Queue!.IsIdle) && System.Diagnostics.Stopwatch.GetElapsedTime(start) < longestLeave;
		if (Looper.MyLooper() != Looper.MainLooper) {
			while (IsDue()) // The debugger lets the main thread run meanwhile.
				Thread.Sleep(20);
			return;
		}
		if (!IsDue())
			return;
		using var resting = System.Windows.Threading.Dispatcher.CurrentDispatcher.DisableProcessing();
		nint type = JNIEnv.FindClass("org/librewpf/ModalLoop"); // OpenAvalon's, for its dialogs
		nint loop = JNIEnv.NewObject(type, JNIEnv.GetMethodID(type, "<init>", "()V"));
		using var handler = new Handler(Looper.MainLooper!);
		bool hasEnded = false;
		void Check()
		{
			if (hasEnded)
				return;
			if (IsDue())
				handler.PostDelayed(Check, 20);
			else {
				hasEnded = true;
				JNIEnv.CallVoidMethod(loop, JNIEnv.GetMethodID(type, "exit", "()V"));
			}
		}
		isLeaving = true;
		try {
			handler.Post(Check);
			while (!hasEnded)
				try {
					JNIEnv.CallVoidMethod(loop, JNIEnv.GetMethodID(type, "run", "()V"));
				} catch (InvalidOperationException) {
					// An event of the screen for the program's windows, whose dispatcher rests.
				}
		} finally { // also when the debugger ends the evaluation
			hasEnded = true;
			isLeaving = false;
			PostChanges();
			JNIEnv.DeleteLocalRef(loop);
			JNIEnv.DeleteGlobalRef(type);
		}
	}

	internal static System.Windows.Application CreateApplication()
		=> IdeFiles.Method<Func<Action, System.Windows.Application>>("Android.Ide.ProgramHost", "CreateApplication")(StartForms);

	/// <summary>Windows Forms asks a platform for everything that an operating system does. It gets the web version's, which has its windows on one surface.</summary>
	static void StartForms()
	{
		RegisterFonts();
		LibreWpfSurfaceHost host = LibreWpfWindowRouter.Hosts[0];
		const string name = "OpenDevelop.Launchers.Browser.WindowsForms";
		AssemblyLoadContext.Default.LoadFromAssemblyPath(System.IO.Path.Combine(IdeFiles.Folder, "program", name + ".dll")).GetType(name + ".FormsPlatform", throwOnError: true)!.GetMethod("Start")!
			.CreateDelegate<Action<ProGpuWpfCompositionTarget, Action, Action<Func<bool>>, Func<bool>, Func<double>>>()
			(host.Target, host.InvalidateRender, keepRunning => LibreWpfSurfaceHost.NestedLoop!(keepRunning), () => true, () => host.PopupDeviceScale);
		// The forms are drawn from the corner of the screen, and get their input from a window of WPF, which begins below the status bar.
		var screen = new ProGPU.Scene.ContainerVisual();
		foreach (ProGPU.Scene.Visual layer in host.Target.Compositor.GetExternalLayers!())
			screen.AddChild(layer);
		ProGPU.Scene.Visual[] layers = [screen];
		host.Target.Compositor.GetExternalLayers = () => {
			if (host.ActiveWindow is { } window) {
				var bars = PlatformInsets.GetSafeAreaInsets(window);
				screen.Offset = new((float)(bars.Left * host.PopupDeviceScale), (float)(bars.Top * host.PopupDeviceScale));
			}
			return layers;
		};
		// Back would close the window of WPF that stands for the screen of the forms.
		var closeForm = IdeFiles.Method<Action>("Android.Ide.ProgramHost", "CloseForm");
		System.Windows.EventManager.RegisterClassHandler(typeof(System.Windows.Window), PlatformNavigation.BackRequestedEvent, new System.Windows.RoutedEventHandler((_, e) => {
			e.Handled = true;
			closeForm();
		}));
	}

	/// <summary>ProGPU knows the folders of desktops only. These are Android's fonts, also under the names that programs for Windows ask for.</summary>
	static void RegisterFonts()
	{
		(string File, string[] Names)[] fonts = [
			("Roboto-Regular", ["Roboto", "Segoe UI", "Microsoft Sans Serif", "Arial", "Tahoma", "Verdana"]),
			("NotoSerif-Regular", ["Noto Serif", "Times New Roman", "Georgia"]),
			("NotoSerif-Bold", ["Noto Serif", "Times New Roman", "Georgia"]),
			("NotoSerif-Italic", ["Noto Serif", "Times New Roman", "Georgia"]),
			("NotoSerif-BoldItalic", ["Noto Serif", "Times New Roman", "Georgia"]),
			("DroidSansMono", ["Droid Sans Mono", "Consolas", "Courier New"])
		];
		foreach (var (name, names) in fonts) {
			string file = $"/system/fonts/{name}.ttf";
			if (!System.IO.File.Exists(file))
				continue;
			var font = new TtfFont(System.IO.File.ReadAllBytes(file));
			foreach (string family in names)
				FontApi.Manager.RegisterFont(family, new Lazy<TtfFont>(font), FontStyleRequest.FromFont(font));
		}
		// OpenAvalon has put the fonts of the package there, one with all characters among them.
		foreach (string file in System.IO.Directory.GetFiles(IdeFiles.Data, "MapleMono*.ttf"))
			FontApi.Manager.RegisterFont(new Lazy<TtfFont>(() => new TtfFont(System.IO.File.ReadAllBytes(file))), isFallback: true);
	}

	/// <summary>Shows the program's screen in front of the IDE.</summary>
	internal static void Open(bool isDebugged)
	{
		ProgramActivity.isDebugged = isDebugged;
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
