using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using LibreWPF.Hosting;
using ObjCRuntime;
using UIKit;

namespace OpenDevelop.Launchers.iPad;

/// <summary>
/// A window of iPadOS for a program of the user with WPF or Windows Forms, beside the IDE's. The program draws in it from the second runtime (Windows/Surface.cs), and
/// gets the mouse and the keyboard as messages. A finger is a mouse too. A WPF window of the IDE opens and closes it, as OpenAvalon has that already; nobody sees that one.
/// </summary>
static class ProgramWindow
{
	/// <summary>How long iPadOS gets to take the window from the front.</summary>
	static readonly TimeSpan longestReturn = TimeSpan.FromSeconds(2);

	/// <summary>On the thread of the user interface.</summary>
	/// <param name="send">Gives the program a message, see Windows/Surface.cs.</param>
	/// <param name="closed">The window has gone, by the user or by the result. Gets whether iPadOS did not open it.</param>
	/// <returns>Closes the window.</returns>
	public static Action Open(string title, Action<string> send, Action<bool> closed)
	{
		var window = new Window { Title = title };
		PlatformWindows.SetOpensNewScene(window, true);
		UIWindowScene? scene = null;
		UIWindow? cover = null;
		bool isRefused = false;
		window.Loaded += (_, _) => {
			if (cover != null)
				return;
			scene = FindScene(window);
			if (scene == null || scene == FindScene(Application.Current.MainWindow)) {
				// OpenAvalon shows it over the IDE then.
				isRefused = true;
				window.Dispatcher.BeginInvoke(window.Close);
				return;
			}
			scene.Title = title;
			cover = new UIWindow(scene) { RootViewController = new ProgramViewController(send), WindowLevel = UIWindowLevel.Normal + 1 };
			cover.MakeKeyAndVisible();
		};
		window.Closed += (_, _) => {
			if (cover != null) {
				((ProgramViewController)cover.RootViewController!).Stop();
				cover.Hidden = true;
			}
			cover = null;
			closed(isRefused);
		};
		window.Show();
		return () => Close(scene, window.Close);
	}

	static UIWindowScene? FindScene(Window window) => UIApplication.SharedApplication.ConnectedScenes.ToArray().OfType<UIWindowScene>()
		.FirstOrDefault(scene => scene.Windows.Any(shown => shown.RootViewController is LibreWpfViewController { Host: { } host } && host.Contains(window)));

	/// <summary>
	/// OpenAvalon brings the IDE to the front when a window there closes. With both windows side by side iPadOS shows the home screen then and pauses
	/// the IDE. So the scene goes first, and the window when it is no longer active.
	/// </summary>
	static void Close(UIWindowScene? scene, Action close)
	{
		static bool IsInFront(UIWindowScene scene) => scene.ActivationState is UISceneActivationState.ForegroundActive or UISceneActivationState.ForegroundInactive;

		if (scene == null || !IsInFront(scene) || FindScene(Application.Current.MainWindow) is not { } ide) {
			close();
			return;
		}
		if (IsInFront(ide))
			UIApplication.SharedApplication.RequestSceneSessionDestruction(scene.Session, null, null);
		else {
#pragma warning disable CA1422 // The request of iOS 17 does the same.
			UIApplication.SharedApplication.RequestSceneSessionActivation(ide.Session, null, null, null);
#pragma warning restore CA1422
		}
		long start = Stopwatch.GetTimestamp();
		NSTimer.CreateRepeatingScheduledTimer(0.1, timer => {
			if (scene.ActivationState == UISceneActivationState.ForegroundActive && Stopwatch.GetElapsedTime(start) < longestReturn)
				return;
			timer.Invalidate();
			close();
		});
	}
}

sealed class ProgramViewController(Action<string> send) : UIViewController
{
	static readonly Func<int, string?> getKeyName = Get<Func<int, string?>>("GetKeyName");
	static readonly Func<UIKeyModifierFlags, HardwareModifiers> getModifiers = Get<Func<UIKeyModifierFlags, HardwareModifiers>>("GetModifiers");

	static T Get<T>(string method) where T : Delegate
		=> typeof(LibreWpfViewController).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<T>();

	// UIKit does not repeat a key that is held.
	const double repeatDelay = 0.4, repeatInterval = 0.05;

	int button;
	bool hasSurface;
	NSObject[] observers = [];
	NSTimer? repeating;
	string? repeated;

	public override void LoadView()
	{
		var view = new ProgramView(this) { MultipleTouchEnabled = false, BackgroundColor = UIColor.SystemBackground };
		view.AddGestureRecognizer(new UIHoverGestureRecognizer(OnHover));
		view.AddGestureRecognizer(new UIPanGestureRecognizer(OnWheel) { AllowedScrollTypesMask = UIScrollTypeMask.All, AllowedTouchTypes = [] });
		View = view;
	}

	public override bool CanBecomeFirstResponder => true;

	public override void ViewDidAppear(bool animated)
	{
		base.ViewDidAppear(animated);
		BecomeFirstResponder();
	}

	public override void ViewDidLayoutSubviews()
	{
		base.ViewDidLayoutSubviews();
		if (View?.Window is not { } window)
			return;
		double scale = window.WindowScene?.Screen.Scale ?? 2;
		View.ContentScaleFactor = (nfloat)scale;
		string size = $"{(int)Math.Ceiling(View.Bounds.Width * scale)}\t{(int)Math.Ceiling(View.Bounds.Height * scale)}\t{Text(scale)}";
		if (hasSurface) {
			send("size\t" + size);
			return;
		}
		hasSurface = true;
		// The program releases it. The window may have gone when the message arrives.
		View.Layer.DangerousRetain();
		send($"surface\t{(nint)View.Layer.Handle}\t{size}");
		observers = [
			UIScene.Notifications.ObserveDidEnterBackground(window.WindowScene!, (_, _) => send("hide")),
			UIScene.Notifications.ObserveWillEnterForeground(window.WindowScene!, (_, _) => send("show")),
		];
	}

	public void Stop()
	{
		StopRepeating();
		foreach (NSObject observer in observers)
			observer.Dispose();
	}

	static string Text(double number) => number.ToString(CultureInfo.InvariantCulture);

	void Send(string kind, CGPoint place, UIKeyModifierFlags modifiers, string more = "")
	{
		double scale = View!.ContentScaleFactor;
		send($"{kind}\t{Text(place.X * scale)}\t{Text(place.Y * scale)}\t{(int)getModifiers(modifiers)}\t{more}");
	}

	public void OnTouch(UITouch touch, UITouchPhase phase, UIEvent? evt)
	{
		CGPoint place = touch.LocationInView(View);
		UIKeyModifierFlags modifiers = evt?.ModifierFlags ?? 0;
		switch (phase) {
			case UITouchPhase.Began:
				BecomeFirstResponder();
				button = ((evt?.ButtonMask ?? 0) & UIEventButtonMask.Secondary) != 0 ? 2 : 1;
				Send("down", place, modifiers, button.ToString());
				break;
			case UITouchPhase.Moved:
				Send("move", place, modifiers);
				break;
			default:
				if (button != 0)
					Send("up", place, modifiers, button.ToString());
				button = 0;
				break;
		}
	}

	void OnHover(UIHoverGestureRecognizer hover)
	{
		if (button != 0)
			return;
		if (hover.State is UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed)
			Send("move", hover.LocationInView(View), hover.ModifierFlags);
		else if (hover.State is UIGestureRecognizerState.Ended or UIGestureRecognizerState.Cancelled)
			send("leave");
	}

	void OnWheel(UIPanGestureRecognizer pan)
	{
		if (pan.State is not (UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed))
			return;
		double distance = pan.TranslationInView(View).Y;
		pan.SetTranslation(CGPoint.Empty, View);
		Send("wheel", pan.LocationInView(View), pan.ModifierFlags, Text(distance / LibreWpfSurfaceHost.WheelNotch));
	}

	public override void PressesBegan(NSSet<UIPress> presses, UIPressesEvent evt)
	{
		if (!SendKeys(presses, isDown: true))
			base.PressesBegan(presses, evt);
	}

	public override void PressesEnded(NSSet<UIPress> presses, UIPressesEvent evt)
	{
		if (!SendKeys(presses, isDown: false))
			base.PressesEnded(presses, evt);
	}

	public override void PressesCancelled(NSSet<UIPress> presses, UIPressesEvent evt)
	{
		SendKeys(presses, isDown: false);
		base.PressesCancelled(presses, evt);
	}

	bool SendKeys(NSSet<UIPress> presses, bool isDown)
	{
		// The usages of the USB tables for a keyboard.
		static bool IsText(int code) => code is >= 4 and <= 39 or >= 44 and <= 56 or >= 84 and <= 87 or >= 89 and <= 99;
		const int firstModifier = 224;

		bool isKey = false;
		foreach (UIPress press in presses.ToArray()) {
			if (press.Key is not { } key || getKeyName((int)key.KeyCode) is not { } name)
				continue;
			isKey = true;
			int code = (int)key.KeyCode;
			HardwareModifiers modifiers = getModifiers(key.ModifierFlags);
			if (!isDown) {
				if (name == repeated || code >= firstModifier)
					StopRepeating();
				send($"keyup\t{name}\t{(int)modifiers}");
				continue;
			}
			// Alt and a letter is an access key, not one of the characters that iPadOS has for it.
			string text = !IsText(code) || (modifiers & HardwareModifiers.Control) != 0 ? "" : (modifiers & HardwareModifiers.Alt) != 0 ? key.CharactersIgnoringModifiers : key.Characters;
			string message = $"keydown\t{name}\t{(int)modifiers}\t{text}";
			send(message);
			StopRepeating();
			if (code < firstModifier) {
				repeated = name;
				repeating = NSTimer.CreateScheduledTimer(repeatDelay, _ => repeating = NSTimer.CreateRepeatingScheduledTimer(repeatInterval, _ => send(message)));
			}
		}
		return isKey;
	}

	void StopRepeating()
	{
		repeating?.Invalidate();
		(repeating, repeated) = (null, null);
	}
}

sealed class ProgramView(ProgramViewController owner) : UIView
{
	[Export("layerClass")]
	public static Class LayerClass() => new(typeof(CAMetalLayer));

	public override void TouchesBegan(NSSet touches, UIEvent? evt) => Dispatch(touches, UITouchPhase.Began, evt);
	public override void TouchesMoved(NSSet touches, UIEvent? evt) => Dispatch(touches, UITouchPhase.Moved, evt);
	public override void TouchesEnded(NSSet touches, UIEvent? evt) => Dispatch(touches, UITouchPhase.Ended, evt);
	public override void TouchesCancelled(NSSet touches, UIEvent? evt) => Dispatch(touches, UITouchPhase.Cancelled, evt);

	void Dispatch(NSSet touches, UITouchPhase phase, UIEvent? evt)
	{
		foreach (UITouch touch in touches.ToArray<UITouch>())
			owner.OnTouch(touch, phase, evt);
	}
}
