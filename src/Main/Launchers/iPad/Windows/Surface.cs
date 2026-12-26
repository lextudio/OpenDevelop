using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Packaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using LibreWPF.Hosting;
using ProGPU.Backend;
using ProGPU.Backend.Dawn;
using ProGPU.Wpf.Interop;
using Silk.NET.WebGPU;

namespace OpenDevelop.Launchers.iPad.Windows;

/// <summary>
/// Draws the windows of a WPF program on a layer in the IDE's half of the process, and gives them the input that ../ProgramWindow.cs sends. Everything
/// happens on the thread of the program, when WPF has nothing else to do there. OpenAvalon is loaded once for all programs, because only then its code is
/// that which was compiled ahead; so what it keeps of a program is taken away before the next one.
/// </summary>
public static unsafe class Surface
{
	const BindingFlags Hidden = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	/// <summary>How long to wait for a message, which ends the wait. Work from another thread and timers wait for its end.</summary>
	const int BusyMilliseconds = 4, IdleMilliseconds = 15;
	/// <summary>The time after a picture in which the next one is likely.</summary>
	const int BusyTime = 200;
	static readonly TimeSpan longestEnd = TimeSpan.FromSeconds(5);

	/// <summary>Of the one program that has a window.</summary>
	static readonly SemaphoreSlim turn = new(1);
	[ThreadStatic] static bool hasTurn;
	static readonly Queue<string> taken = [];
	static BlockingCollection<string> messages = null!;
	static Action checkEnd = null!;
	static Action<string> send = null!;
	static LibreWpfSurfaceHost? host;
	static DawnGpuContext? dawn;
	static uint width, height;
	static double scale;
	static bool isVisible;
	static long lastPicture;

	/// <summary>Returns when the IDE has opened its window.</summary>
	/// <param name="messages">Lines with tabs between their fields, the kind first.</param>
	/// <param name="checkEnd">Throws when the program has been ended.</param>
	/// <param name="send">Sends "next" when a message was taken.</param>
	public static void Start(BlockingCollection<string> messages, Action checkEnd, Action<string> send)
	{
		if (!turn.Wait(longestEnd))
			throw new InvalidOperationException("The program before has not closed its window yet.");
		hasTurn = true;
		(Surface.messages, Surface.checkEnd, Surface.send) = (messages, checkEnd, send);
		taken.Clear();
		string[] first;
		do {
			checkEnd();
			Take(IdleMilliseconds);
			first = taken.TryDequeue(out string? message) ? message.Split('\t') : [];
			if (first is ["close"])
				throw new InvalidOperationException("iPadOS has closed the window of the program.");
		} while (first is not ["surface", ..]);
		SetSize(first.AsSpan(2));
		nint layer = nint.Parse(first[1]);
		using (var source = DawnNativeWindowSource.CreateMetalLayer(layer)) {
			dawn = DawnGpuContext.CreateNativePresentation(source);
			dawn.AttachNativePresentation(source, width, height);
		}
		objc_release(layer);
		ForgetProgram();
		// WPF asks for it whenever its queue is empty, also in a dialog.
		LibreWpfSurfaceHost.NestedLoop = keepRunning => {
			while (keepRunning())
				Turn();
		};
		System.Windows.Media.ProGPU.ProGpuWpfNativeMediaServices.Initialize();
		host = new LibreWpfSurfaceHost(dawn.Context, dawn.Context.SwapChainFormat);
		AddRunLoop();
		PlatformTheme.Set(isDark: false);
		host.Resize(width, height, scale);
		LibreWpfWindowRouter.SetKeyHost(host);
		host.SetActive(true);
		isVisible = true;
	}

	/// <summary>On the thread of <see cref="Start"/>, also after an error in it. The program has ended.</summary>
	public static void Stop()
	{
		if (!hasTurn)
			return;
		try {
			host?.Dispose();
			dawn?.Dispose();
			Dispatcher.CurrentDispatcher.InvokeShutdown();
		} catch (Exception e) {
			// Of a handler of the program, for example, which has ended.
			Debug.WriteLine(e);
		} finally {
			(host, dawn) = (null, null);
			turn.Release();
		}
	}

	/// <summary>WPF allows one application in a process, and knows its resources by their address, which the next program has too.</summary>
	static void ForgetProgram()
	{
		static FieldInfo Get(Type type, string field) => type.GetField(field, Hidden) ?? throw new MissingFieldException(type.FullName, field);
		static Type Find(Type neighbour, string name) => neighbour.Assembly.GetType(name, throwOnError: true)!;

		Get(typeof(Application), "_appCreatedInThisAppDomain").SetValue(null, false);
		Get(typeof(Application), "_isShuttingDown").SetValue(null, false);
		Get(typeof(Application), "_appInstance").SetValue(null, null);
		Get(typeof(Application), "_resourceAssembly").SetValue(null, null);

		Type container = Find(typeof(Application), "MS.Internal.AppModel.ResourceContainer");
		Get(container, "s_applicationResourceManagerWrapper").SetValue(null, null);
		((IDictionary)Get(container, "s_registeredResourceManagers").GetValue(null)!).Clear();
		Type packages = Find(typeof(UIElement), "MS.Internal.IO.Packaging.PreloadedPackages");
		packages.GetMethod("Clear", Hidden)!.Invoke(null, null);
		packages.GetMethod("AddPackage", Hidden, [typeof(Uri), typeof(Package), typeof(bool)])!
			.Invoke(null, [new Uri("application:///"), Activator.CreateInstance(container, nonPublic: true), true]);
		Type images = Find(typeof(UIElement), "System.Windows.Media.Imaging.ImagingCache");
		foreach (string field in (string[])["_imageCache", "_decoderCache"])
			((Hashtable)Get(images, field).GetValue(null)!).Clear();
	}

	/// <summary>Application.Run is to return at the end of the program, as on a desktop. OpenAvalon's host for phones has no loop, because the system has it.</summary>
	static void AddRunLoop()
	{
		AppContext.SetSwitch("LibreWPF.Application.PlatformOwnsRunLoop", false);
		var isShuttingDown = typeof(Application).GetProperty("IsShuttingDown", Hidden)!.GetMethod!.CreateDelegate<Func<bool>>();
		var isShown = typeof(Application).GetMethod("IsPortableRunWindow", Hidden)!.CreateDelegate<Func<Application, Window, bool>>();
		var callbacks = (PortableWindowActivationCallbacks)typeof(LibreWpfWindowRouter).GetMethod("CreateWindowCallbacks", Hidden)!.Invoke(null, null)!;
		typeof(PortableWindowActivationCallbacks).GetField("<Run>k__BackingField", Hidden)!.SetValue(callbacks, (Action<object>)(window => {
			while (Application.Current is { Dispatcher.HasShutdownStarted: false } application && !isShuttingDown() && isShown(application, (Window)window))
				Turn();
		}));
		if (!PortableWpfServiceRegistry.TryGetWindowActivationService(PortableWpfServiceKey.PresentationFramework, out var windows))
			throw new InvalidOperationException("WPF takes no window host.");
		windows.Register(callbacks);
	}

	static void SetSize(ReadOnlySpan<string> size) => (width, height, scale) = (uint.Parse(size[0]), uint.Parse(size[1]), Parse(size[2]));

	static double Parse(string number) => double.Parse(number, CultureInfo.InvariantCulture);

	static void Take(int milliseconds)
	{
		if (!messages.TryTake(out string? lines, milliseconds))
			return;
		foreach (string line in lines.Split('\n'))
			taken.Enqueue(line);
		send("next");
	}

	static void Turn()
	{
		checkEnd();
		if (taken.Count == 0)
			Take(Stopwatch.GetElapsedTime(lastPicture).TotalMilliseconds < BusyTime ? BusyMilliseconds : IdleMilliseconds);
		// A handler can open a dialog, whose loop goes on with the next one.
		while (taken.TryDequeue(out string? message))
			Handle(message.Split('\t'));
		LibreWpfSurfaceHost.PumpDispatcher();
		if (isVisible && host!.NeedsRender)
			Draw();
	}

	static void Handle(string[] message)
	{
		HardwareModifiers Modifiers(int index) => (HardwareModifiers)int.Parse(message[index]);
		switch (message[0]) {
			case "size":
				SetSize(message.AsSpan(1));
				host!.Resize(width, height, scale);
				break;
			case "show" or "hide":
				// iPadOS refuses pictures of an application in the background.
				isVisible = message[0] == "show";
				host!.InvalidateRender();
				break;
			case "move":
				host!.MouseMove(Parse(message[1]), Parse(message[2]), Modifiers(3));
				break;
			case "down" or "up":
				host!.MouseButton(Parse(message[1]), Parse(message[2]), int.Parse(message[4]), message[0] == "down", Modifiers(3));
				break;
			case "wheel":
				host!.MouseWheel(Parse(message[1]), Parse(message[2]), Parse(message[4]), Modifiers(3));
				break;
			case "leave":
				host!.MouseLeave();
				break;
			case "keydown":
				host!.KeyDown(message[1], Modifiers(2), message[3] == "" ? null : message[3]);
				break;
			case "keyup":
				host!.KeyUp(message[1], Modifiers(2));
				break;
			case "close":
				host!.CloseAll();
				break;
		}
	}

	static void Draw()
	{
		WgpuContext context = dawn!.Context;
		if (!context.TryReconfigureIfNeeded(width, height))
			return;
		// The main thread of an application has a pool for each event, this one has none.
		nint pool = objc_autoreleasePoolPush();
		try {
			var texture = new SurfaceTexture();
			context.Api.SurfaceGetCurrentTexture(context.Surface, &texture);
			if (texture.Status != SurfaceGetCurrentTextureStatus.Success) {
				if (texture.Texture != null)
					context.Api.TextureRelease(texture.Texture);
				host!.InvalidateRender();
				if (texture.Status is SurfaceGetCurrentTextureStatus.Outdated or SurfaceGetCurrentTextureStatus.Lost)
					context.TryConfigureSwapChain(width, height, refreshCapabilities: true);
				return;
			}
			var description = new TextureViewDescriptor {
				Format = context.SwapChainFormat, Dimension = TextureViewDimension.Dimension2D, MipLevelCount = 1, ArrayLayerCount = 1, Aspect = TextureAspect.All
			};
			TextureView* view = context.Api.TextureCreateView(texture.Texture, &description);
			try {
				host!.Render(view);
				context.Api.SurfacePresent(context.Surface);
			} finally {
				if (view != null)
					context.Api.TextureViewRelease(view);
				context.Api.TextureRelease(texture.Texture);
			}
		} finally {
			objc_autoreleasePoolPop(pool);
		}
		lastPicture = Stopwatch.GetTimestamp();
	}

	[DllImport("/usr/lib/libobjc.A.dylib")]
	static extern nint objc_autoreleasePoolPush();

	[DllImport("/usr/lib/libobjc.A.dylib")]
	static extern void objc_autoreleasePoolPop(nint pool);

	[DllImport("/usr/lib/libobjc.A.dylib")]
	static extern void objc_release(nint value);
}
