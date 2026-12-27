using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Packaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using LibreWinForms.Platform;
using LibreWPF.Hosting;
using OpenDevelop.Launchers.Browser.WindowsForms;
using ProGPU.Backend;
using ProGPU.Backend.Dawn;
using ProGPU.Text;
using ProGPU.Wpf.Interop;
using Silk.NET.WebGPU;
using Forms = System.Windows.Forms;

namespace OpenDevelop.Launchers.iPad.Windows;

/// <summary>
/// Draws the windows of a program with WPF or Windows Forms on a layer in the IDE's half of the process, and gives them the input that ../ProgramWindow.cs sends. Everything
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
	static bool isVisible, hasForms;
	/// <summary>Whether the errors in handlers of Windows Forms are to leave the program, by its own choice or because it is debugged.</summary>
	static Func<bool> goToDebugger = null!;
	static long lastPicture;

	/// <summary>Returns when the IDE has opened its window.</summary>
	/// <param name="messages">Lines with tabs between their fields, the kind first.</param>
	/// <param name="checkEnd">Throws when the program has been ended.</param>
	/// <param name="send">Sends "next" when a message was taken.</param>
	/// <param name="formsProgram">The file of a program with Windows Forms.</param>
	public static void Start(BlockingCollection<string> messages, Action checkEnd, Action<string> send, string? formsProgram)
	{
		if (!turn.Wait(longestEnd))
			throw new InvalidOperationException("The program before has not closed its window yet.");
		hasTurn = true;
		(Surface.messages, Surface.checkEnd, Surface.send, hasForms) = (messages, checkEnd, send, formsProgram != null);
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
		if (formsProgram != null)
			StartForms(formsProgram);
	}

	/// <summary>On the thread of <see cref="Start"/>, also after an error in it. The program has ended.</summary>
	public static void Stop()
	{
		if (!hasTurn)
			return;
		foreach (Action end in (Action[])[() => { if (hasForms) ForgetForms(); }, () => host?.Dispose(), () => dawn?.Dispose(), Dispatcher.CurrentDispatcher.InvokeShutdown]) {
			try {
				end();
			} catch (Exception e) {
				// Of a handler of the program, for example, which has ended.
				Debug.WriteLine(e);
			}
		}
		(host, dawn) = (null, null);
		turn.Release();
	}

	static FieldInfo Get(Type type, string field) => type.GetField(field, Hidden) ?? throw new MissingFieldException(type.FullName, field);

	/// <summary>Windows Forms asks a platform for everything that an operating system does. It gets the web version's, which has its windows on one surface.</summary>
	static void StartForms(string program)
	{
		// The start code of the program has registered the one for desktops. It holds more services, which the next program registers again.
		if (LibrePlatform.IsRegistered)
			LibrePlatform.Current.Dispose();
		// ProGPU knows the folders of desktops only. The runtime keeps this for the next programs.
		FieldInfo fonts = Get(typeof(FontApi), "s_cachedSystemFonts");
		if (fonts.GetValue(null) is not List<FontInfo> { Count: > 0 }) {
			fonts.SetValue(null, new DirectoryInfo("/System/Library/Fonts").EnumerateFiles("*", SearchOption.AllDirectories)
				.Where(file => file.Extension.ToLowerInvariant() is ".ttf" or ".ttc" or ".otf").SelectMany(file => FontApi.ParseFontInfos(file.FullName)).ToList());
		}
		LibreWpfSurfaceHost host = Surface.host!;
		FormsPlatform.Start(host.Target, host.InvalidateRender, condition => LibreWpfSurfaceHost.NestedLoop!(condition), () => true, () => host.PopupDeviceScale);

		// Otherwise those of the IDE.
		Get(typeof(Forms.Application), "s_executablePath").SetValue(null, program);
		Get(typeof(Forms.Application), "s_startupPath").SetValue(null, Path.GetDirectoryName(program) + "/");
		goToDebugger = typeof(Forms.NativeWindow).GetProperty("WndProcShouldBeDebuggable", Hidden)!.GetMethod!.CreateDelegate<Func<bool>>();
		// A handler would keep the errors from the debugger.
		if (Debugger.IsAttached)
			return;
		// What Windows Forms does itself, but its Quit ends the process, and that is the IDE's. A handler of the program takes the place of this one.
		Forms.Application.ThreadException += (_, e) => {
			checkEnd();
			using var dialog = new Forms.ThreadExceptionDialog(e.Exception);
			if (dialog.ShowDialog() == Forms.DialogResult.Abort)
				Forms.Application.Exit();
		};
	}

	/// <summary>The next program has windows with the same handles.</summary>
	static void ForgetForms()
	{
		static void Clear(Type type, params ReadOnlySpan<string> fields)
		{
			foreach (string name in fields) {
				FieldInfo field = Get(type, name);
				if (field.GetValue(null) is IDictionary items)
					items.Clear();
				else
					field.SetValue(null, null); // Zero for a number, false for a condition.
			}
		}
		Clear(typeof(Forms.NativeWindow), "s_windowHandles", "s_windowIds", "s_anyHandleCreatedInApp", "s_userSetProcFlagsForApp");
		Clear(typeof(Forms.Application).GetNestedType("ThreadContext", Hidden)!, "s_contextHash", "s_totalMessageLoopCount", "s_baseLoopReason");
		Clear(typeof(Forms.Application), "s_eventHandlers", "s_forms", "s_exiting", "s_parkingWindowCreated", "s_useWaitCursor", "s_colorMode", "s_defaultFont", "s_defaultFontScaled",
			"s_executablePath", "s_startupPath", "s_appFileVersion", "s_mainType", "s_companyName", "s_productName", "s_productVersion", "s_safeTopLevelCaptionSuffix");
		if (LibrePlatform.IsRegistered)
			LibrePlatform.Current.Dispose();
		Clear(typeof(LibrePlatform), "s_current");
	}

	/// <summary>WPF allows one application in a process, and knows its resources by their address, which the next program has too.</summary>
	static void ForgetProgram()
	{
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
		while (taken.TryDequeue(out string? message)) {
			try {
				Handle(message.Split('\t'));
			} catch (Exception e) when (hasForms && !goToDebugger()) {
				// Windows Forms does this for the messages of a window, but the input comes without them.
				checkEnd();
				Forms.Application.OnThreadException(e);
			}
		}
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
				if (hasForms)
					Forms.Application.Exit();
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
