using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using LibreWPF.Hosting;

namespace OpenDevelop.Launchers.Android;

/// <summary>Shows the first start of a version, which unpacks the IDE's files, and then starts the IDE.</summary>
[Activity(Name = "com.lextudio.opendevelop.SetupActivity", Exported = false, Theme = "@style/StartTheme",
	ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.Density | ConfigChanges.UiMode | ConfigChanges.FontScale)]
internal sealed class SetupActivity : Activity
{
	StartScreen screen = null!;
	Button retry = null!;

	protected override void OnCreate(Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);
		Window!.AddFlags(WindowManagerFlags.KeepScreenOn);
		screen = new StartScreen(this);
		retry = new Button(this) { Text = "Try again" };
		retry.Click += (_, _) => Unpack();
		screen.AddView(retry, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { Gravity = GravityFlags.Center });
		SetContentView(screen);
		Unpack();
	}

	async void Unpack()
	{
		screen.Message = "Unpacking the files of this version. This happens once after an installation or an update.";
		screen.ShowsProgress = true;
		retry.Visibility = ViewStates.Invisible;
		var work = PackedFiles.UnpackAsync();
		while (!work.IsCompleted) {
			screen.Progress = PackedFiles.Progress;
			await Task.WhenAny(work, Task.Delay(200));
		}
		if (IsFinishing || IsDestroyed)
			return;
		if (work.Exception?.InnerException is { } error) {
			Console.WriteLine("[launcher] unpacking failed: " + error);
			screen.Message = error.Message;
			screen.ShowsProgress = false;
			retry.Visibility = ViewStates.Visible;
			return;
		}
		StartActivity(new Intent(this, typeof(LibreWpfActivity)));
		Finish();
	}
}
