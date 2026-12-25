using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;

namespace OpenDevelop.Launchers.Android;

/// <summary>
/// What is seen until the IDE has a window, as in the web version: the logo that puts itself together, the name and a bar. Android's render thread
/// plays both the logo (make-start-logo.ps1) and the bar, so they go on while the start keeps the main thread busy.
/// </summary>
sealed class StartScreen : LinearLayout
{
	static readonly Color bright = Color.Rgb(0xA7, 0x9E, 0xFF);

	readonly TextView message;
	readonly ProgressBar bar;
	readonly ImageView logo;

	public StartScreen(Context context) : base(context)
	{
		var metrics = context.Resources!.DisplayMetrics!;
		int Pixels(int size) => (int)(size * metrics.Density);
		Orientation = global::Android.Widget.Orientation.Vertical;
		SetGravity(GravityFlags.Center);
		SetPadding(Pixels(32), 0, Pixels(32), 0);
		// Keeps touches from the window below.
		Clickable = true;
		var background = new GradientDrawable();
		background.SetGradientType(GradientType.RadialGradient);
		background.SetColors([Color.Rgb(0x2F, 0x27, 0x91), Color.Rgb(0x1A, 0x15, 0x59), Color.Rgb(0x0F, 0x0C, 0x38)]);
		background.SetGradientCenter(0.5f, 0.38f);
		background.SetGradientRadius(Math.Max(metrics.WidthPixels, metrics.HeightPixels) * 0.7f);
		Background = background;

		logo = new ImageView(context);
		logo.SetImageResource(Resource.Drawable.start_logo);
		AddView(logo, new LayoutParams(Pixels(200), Pixels(200)));

		var name = new SpannableString("OpenDevelop");
		name.SetSpan(new ForegroundColorSpan(Color.Rgb(0xB3, 0xA9, 0xFF)), 4, name.Length(), SpanTypes.ExclusiveExclusive);
		var title = new TextView(context) { TextFormatted = name, TextSize = 34, Typeface = Typeface.DefaultBold };
		title.SetTextColor(Color.White);
		title.SetPadding(0, Pixels(22), 0, Pixels(20));
		AddView(title, new LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));

		bar = new ProgressBar(context, null, global::Android.Resource.Attribute.ProgressBarStyleHorizontal) {
			Indeterminate = true,
			IndeterminateTintList = ColorStateList.ValueOf(bright),
			ProgressTintList = ColorStateList.ValueOf(bright),
			ProgressBackgroundTintList = ColorStateList.ValueOf(Color.White),
		};
		AddView(bar, new LayoutParams(Pixels(220), ViewGroup.LayoutParams.WrapContent));

		message = new TextView(context) { TextSize = 13, Gravity = GravityFlags.Center };
		message.SetTextColor(Color.Rgb(0xB9, 0xB6, 0xD6));
		message.SetMinLines(2);
		message.SetPadding(0, Pixels(14), 0, Pixels(14));
		AddView(message, new LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
	}

	protected override void OnAttachedToWindow()
	{
		base.OnAttachedToWindow();
		(logo.Drawable as IAnimatable)?.Start();
	}

	public string Message {
		set => message.Text = value;
	}

	/// <summary>0 to 100, or null for work of unknown length.</summary>
	public int? Progress {
		set {
			bar.Indeterminate = value == null;
			bar.Progress = value ?? 0;
		}
	}

	public bool ShowsProgress {
		set => bar.Visibility = value ? ViewStates.Visible : ViewStates.Invisible;
	}
}
