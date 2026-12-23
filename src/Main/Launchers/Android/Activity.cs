using Android.Content.Res;
using Android.Graphics;
using Android.Views;
using Android.Widget;

namespace LibreWPF.Hosting;

/// <summary>The launcher's part of OpenAvalon's activity: the name of the IDE until its first window is drawn. Android takes its own start
/// picture away with the first frame of the activity, seconds before the IDE has anything to show.</summary>
partial class LibreWpfActivity
{
	static bool drawn;
	View? cover;

	internal static LibreWpfActivity? Current { get; private set; }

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
		bool dark = (Resources!.Configuration!.UiMode & UiMode.NightMask) == UiMode.NightYes;
		var text = new TextView(this) { Text = "OpenDevelop", TextSize = 28, Gravity = GravityFlags.Center };
		text.SetTextColor(dark ? Color.White : Color.Rgb(0x30, 0x30, 0x30));
		text.SetBackgroundColor(dark ? Color.Rgb(0x1F, 0x1F, 0x1F) : Color.Rgb(0xF0, 0xF0, 0xF0));
		cover = text;
		AddContentView(text, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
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
