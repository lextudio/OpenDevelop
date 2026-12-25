using Android.OS;
using Android.Views;
using OpenDevelop.Launchers.Android;

namespace LibreWPF.Hosting;

/// <summary>The launcher's part of OpenAvalon's activity. It hands over to <see cref="SetupActivity"/> when the IDE's files are not there yet, and
/// shows <see cref="StartScreen"/> until the IDE's first window is drawn: Android takes its own start picture away with the first frame of the
/// activity, seconds before the IDE has anything to show.</summary>
partial class LibreWpfActivity
{
	static bool drawn;
	View? cover;

	internal static LibreWpfActivity? Current { get; private set; }

	protected override void OnCreate(Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);
		if (!PackedFiles.AreUnpacked) {
			StartActivity(new Android.Content.Intent(this, typeof(SetupActivity)));
			// Before there is a surface, with which OpenAvalon would start the IDE.
			Finish();
		}
	}

	protected override void OnResume()
	{
		Current = this;
		Cover();
		base.OnResume();
	}

	void Cover()
	{
		if (drawn || cover != null)
			return;
		cover = new StartScreen(this);
		AddContentView(cover, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
	}

	/// <summary>The first window has drawn itself, be it the workbench or a message about a failed start.</summary>
	internal static void Uncover()
	{
		drawn = true;
		if (Current is not { cover: { } cover } activity)
			return;
		activity.cover = null;
		(cover.Parent as ViewGroup)?.RemoveView(cover);
	}
}
