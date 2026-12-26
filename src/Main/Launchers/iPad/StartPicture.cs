using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

namespace OpenDevelop.Launchers.iPad;

/// <summary>
/// Covers the IDE until it is ready, as in the web version: the logo that puts itself together, the name and a bar. Pieces, colours and times are
/// those of index.html (through make-icon.ps1) and page.css. The system draws all movement, so it goes on while the start keeps the thread of the
/// user interface busy.
/// </summary>
static class StartPicture
{
	/// <summary>The width of the logo, and that of the picture in its own units.</summary>
	const float Size = 200, Units = 240;
	const float SparkSize = 36, BarWidth = 220, BarHeight = 3;
	const double FloatStart = 1.8;

	static readonly UIColor bright = UIColor.FromRGB(0xA7, 0x9E, 0xFF);

	static UIWindow? window;

	/// <summary>Shows it as soon as the application has a place on the screen: OpenAvalon's own window is white until the IDE draws.</summary>
	[ModuleInitializer]
	internal static void ShowFirst()
	{
		NSObject observer = null!;
		observer = UIScene.Notifications.ObserveWillConnect((_, e) => {
			observer.Dispose();
			if (e.Notification.Object is UIWindowScene scene)
				Show(scene);
		});
	}

	static void Show(UIWindowScene scene)
	{
		// In a window of its own, above that of the IDE.
		window = new UIWindow(scene) {
			RootViewController = new Content(),
			WindowLevel = UIWindowLevel.Normal + 1,
			BackgroundColor = UIColor.FromRGB(0x1A, 0x15, 0x59),
			Hidden = false,
		};
		window.LayoutIfNeeded();
		CATransaction.Flush(); // The thread has other work from now on.
	}

	public static void TakeAway()
	{
		if (window is not { } shown)
			return;
		window = null;
		UIView.Animate(0.4, () => shown.Alpha = 0, () => {
			shown.Hidden = true;
			shown.Dispose();
		});
	}

	sealed class Content : UIViewController
	{
		readonly CAGradientLayer background = new() {
			LayerType = CAGradientLayerType.Radial,
			Colors = [UIColor.FromRGB(0x2F, 0x27, 0x91).CGColor, UIColor.FromRGB(0x1A, 0x15, 0x59).CGColor, UIColor.FromRGB(0x0F, 0x0C, 0x38).CGColor],
			Locations = [0, 0.45, 1],
		};
		/// <summary>Has no size, so that all parts are placed from the middle.</summary>
		readonly UIView middle = new();

		public override void ViewDidLoad()
		{
			base.ViewDidLoad();
			View!.Layer.AddSublayer(background);
			// The launch screen has one colour.
			Animate(background, new CABasicAnimation { KeyPath = "opacity", From = NSNumber.FromDouble(0), To = NSNumber.FromDouble(1), Duration = 0.5 });
			View.AddSubview(middle);
			AddLogo();
			AddName();
			AddBar();
		}

		public override void ViewDidLayoutSubviews()
		{
			base.ViewDidLayoutSubviews();
			var bounds = View!.Bounds;
			const float x = 0.5f, y = 0.38f;
			var radius = Math.Sqrt(Math.Pow(bounds.Width * x, 2) + Math.Pow(bounds.Height * (1 - y), 2));
			CATransaction.Begin();
			CATransaction.DisableActions = true;
			background.Frame = bounds;
			background.StartPoint = new CGPoint(x, y);
			background.EndPoint = new CGPoint(x + radius / bounds.Width, y + radius / bounds.Height);
			middle.Center = new CGPoint(bounds.GetMidX(), bounds.GetMidY());
			CATransaction.Commit();
		}

		void AddLogo()
		{
			var logo = new CALayer { Bounds = new CGRect(0, 0, Size, Size) };
			middle.Layer.AddSublayer(logo);
			bool moves = !UIAccessibility.IsReduceMotionEnabled;
			// "piece" with its kind and time, followed by a "side" for each of its paths; "gradient" of a kind of side; "spark" with its place and time.
			string[][] lines = [.. File.ReadLines(NSBundle.MainBundle.PathForResource("start-logo", "txt")!).Select(line => line.Split(' ', 2)[1].Split('|').Prepend(line.Split(' ', 2)[0]).ToArray())];
			var gradients = lines.Where(line => line[0] == "gradient").ToDictionary(line => line[1], line => new CGGradient(null, [Color(line[2]), Color(line[3])]));
			for (int i = 0; i < lines.Length; i++) {
				if (lines[i] is ["piece", var kind, var at]) {
					var sides = lines[(i + 1)..].TakeWhile(line => line[0] == "side");
					var piece = new CALayer { Frame = logo.Bounds, Contents = Draw(sides, gradients) };
					logo.AddSublayer(piece);
					if (moves) {
						var (property, from, to) = kind switch {
							"pillar" => ("transform.translation.y", 22, 0),
							"beam" => ("transform.scale", 1.18, 1),
							_ => ("transform.translation.y", -34d, 0d),
						};
						Join(piece, property, from, to, Number(at));
						Join(piece, "opacity", 0, 1, Number(at));
					}
				} else if (moves && lines[i] is ["spark", var x, var y, var time]) {
					AddSpark(logo, new CGPoint(Number(x) / 100 * Size, Number(y) / 100 * Size), FloatStart + Number(time));
				}
			}
			if (!moves)
				return;
			Animate(logo, new CABasicAnimation {
				KeyPath = "transform.translation.y",
				From = NSNumber.FromDouble(0),
				To = NSNumber.FromDouble(-7),
				Duration = 5,
				AutoReverses = true,
				RepeatCount = float.PositiveInfinity,
				TimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.EaseInEaseOut),
			}, FloatStart);
		}

		static void Join(CALayer piece, string property, double from, double to, double at) => Animate(piece, new CABasicAnimation {
			KeyPath = property,
			From = NSNumber.FromDouble(from),
			To = NSNumber.FromDouble(to),
			Duration = 0.5,
			TimingFunction = CAMediaTimingFunction.FromControlPoints(0.2f, 0.9f, 0.3f, 1.15f),
		}, at);

		static void AddSpark(CALayer logo, CGPoint place, double at)
		{
			var spark = new CAGradientLayer {
				LayerType = CAGradientLayerType.Radial,
				Bounds = new CGRect(0, 0, SparkSize, SparkSize),
				Position = place,
				StartPoint = new CGPoint(0.5, 0.5),
				EndPoint = new CGPoint(1, 1),
				Colors = [UIColor.White.CGColor, UIColor.FromRGBA(0xB9, 0xB0, 0xFF, 0x80).CGColor, UIColor.FromRGBA(0xB9, 0xB0, 0xFF, 0).CGColor],
				Locations = [0, 0.3, 0.7],
				Opacity = 0,
			};
			logo.AddSublayer(spark);
			Animate(spark, new CAKeyFrameAnimation {
				KeyPath = "opacity",
				Values = [NSNumber.FromDouble(0), NSNumber.FromDouble(0.9), NSNumber.FromDouble(0), NSNumber.FromDouble(0)],
				KeyTimes = [0, 0.15, 0.45, 1],
				Duration = 2.4,
				RepeatCount = float.PositiveInfinity,
			}, at);
		}

		void AddName()
		{
			var name = new NSMutableAttributedString("OpenDevelop", UIFont.BoldSystemFontOfSize(34), UIColor.White);
			name.AddAttribute(UIStringAttributeKey.ForegroundColor, UIColor.FromRGB(0xB3, 0xA9, 0xFF), new NSRange(4, 7));
			var label = new UILabel { AttributedText = name };
			label.SizeToFit();
			label.Center = new CGPoint(0, Size / 2 + 42);
			middle.AddSubview(label);
		}

		void AddBar()
		{
			var bar = new CALayer {
				Bounds = new CGRect(0, 0, BarWidth, BarHeight),
				Position = new CGPoint(0, Size / 2 + 84),
				CornerRadius = 2,
				MasksToBounds = true,
				BackgroundColor = UIColor.FromWhiteAlpha(1, 0.12f).CGColor,
			};
			const float width = 0.4f * BarWidth;
			var light = new CAGradientLayer {
				Frame = new CGRect(-width, 0, width, BarHeight),
				StartPoint = new CGPoint(0, 0.5),
				EndPoint = new CGPoint(1, 0.5),
				Colors = [bright.ColorWithAlpha(0).CGColor, bright.CGColor, bright.ColorWithAlpha(0).CGColor],
			};
			bar.AddSublayer(light);
			middle.Layer.AddSublayer(bar);
			Animate(light, new CABasicAnimation {
				KeyPath = "transform.translation.x",
				From = NSNumber.FromDouble(0),
				To = NSNumber.FromDouble(3.5 * width),
				Duration = UIAccessibility.IsReduceMotionEnabled ? 6 : 1.5,
				RepeatCount = float.PositiveInfinity,
			});
		}

		static void Animate(CALayer layer, CAAnimation animation, double at = 0)
		{
			animation.BeginTime = layer.ConvertTimeFromLayer(CAAnimation.CurrentMediaTime(), null) + at;
			animation.FillMode = CAFillMode.Backwards;
			animation.RemovedOnCompletion = animation.RepeatCount == 0; // An endless one would end when the application leaves the screen.
			layer.AddAnimation(animation, null);
		}

		static CGImage? Draw(IEnumerable<string[]> sides, Dictionary<string, CGGradient> gradients)
			=> new UIGraphicsImageRenderer(new CGSize(Size, Size)).CreateImage(context => {
				var canvas = context.CGContext;
				canvas.ScaleCTM(Size / Units, Size / Units);
				foreach (string[] side in sides) {
					// Straight lines from point to point: "M120 55.4L168.5 83.4L120 111.4z".
					CGPoint[] points = [.. side[2].Trim('M', 'z').Split('L').Select(point => point.Split(' ')).Select(point => new CGPoint(Number(point[0]), Number(point[1])))];
					canvas.SaveState();
					canvas.AddLines(points);
					canvas.Clip();
					canvas.DrawLinearGradient(gradients[side[1]], new CGPoint(0, points.Min(point => (double)point.Y)), new CGPoint(0, points.Max(point => (double)point.Y)), CGGradientDrawingOptions.None);
					canvas.RestoreState();
				}
			}).CGImage;

		static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

		static CGColor Color(string text)
		{
			int value = int.Parse(text.AsSpan(1), NumberStyles.HexNumber);
			return UIColor.FromRGB((byte)(value >> 16), (byte)(value >> 8), (byte)value).CGColor;
		}
	}
}
