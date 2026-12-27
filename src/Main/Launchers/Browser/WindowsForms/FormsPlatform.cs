using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using LibreWinForms.Platform;
using LibreWinForms.ProGPU;
using ProGPU.Text;
using System.Windows.Media.ProGPU;

namespace OpenDevelop.Launchers.Browser.WindowsForms;

/// <summary>Takes the place of OpenAvalon's Windows Forms for desktops, which needs windows of an operating system: here the tab is the screen, and
/// the program's windows are on its one canvas.</summary>
public static class FormsPlatform
{
	/// <param name="target">draws the page</param>
	/// <param name="render">asks for a frame</param>
	/// <param name="loop">waits while its argument is true; the page goes on meanwhile</param>
	/// <param name="canLoop">whether the caller can wait</param>
	/// <param name="scale">device pixels for each unit of WPF</param>
	public static void Start(ProGpuWpfCompositionTarget target, Action render, Action<Func<bool>> loop, Func<bool> canLoop, Func<double> scale)
	{
		// The program's own start has registered the one for desktops, which has done nothing yet.
		FieldInfo registered = typeof(LibrePlatform).GetField("s_current", BindingFlags.Static | BindingFlags.NonPublic)
			?? throw new MissingFieldException(nameof(LibrePlatform), "s_current");
		registered.SetValue(null, null);
		// PictureBox: the browser checks certificates itself and refuses to be told how, and it has no WebRequest.
		AppContext.SetSwitch("System.Windows.Forms.ServicePointManagerCheckCrl", false);
		AppContext.SetSwitch("System.Windows.Forms.PictureBox.UseWebRequest", false);

		RegisterFonts();
		var dispatcher = new PageDispatcher(loop, canLoop);
		var handles = new ManagedLibreHandleRegistry();
		var desktop = new Desktop(target, render, scale, handles);
		var painting = new PaintService(desktop, handles);
		var text = new ProGpuTextRendererService();
		LibrePlatform.Register(new LibrePlatformServices(
			dispatcher,
			new TimerService(),
			handles,
			desktop,
			desktop,
			painting,
			UnsupportedLibreDesktopCaptureService.Instance,
			UnsupportedLibreNativeFontInteropService.Instance,
			UnsupportedLibreNativeGraphicsInteropService.Instance,
			new ProGpuVisualStyleService(),
			DefaultLibreSystemSettingsService.Instance,
			text,
			DefaultLibrePowerStatusService.Instance,
			new ManagedLibreMessageBoxService(dispatcher, handles, desktop, desktop, painting, text),
			new ManagedLibreColorDialogService(dispatcher, handles, desktop, desktop, painting, text),
			new ManagedLibreFontDialogService(dispatcher, handles, desktop, desktop, painting, text, new ProGpuFontCatalog()),
			new FileDialogService(),
			new DefaultLibreInputLanguageService(CultureInfo.CurrentCulture),
			new DragDropService(dispatcher, desktop),
			new ProGpuPopupSurfaceService(dispatcher, desktop, painting),
			new ProGpuClipboardService()));
	}

	/// <summary>A browser has no fonts of a system. These are the page's, also under the names that programs for Windows ask for.</summary>
	static void RegisterFonts()
	{
		if (!Directory.Exists("/fonts")) // The iPad has a system's.
			return;
		const int LoadedAtOnce = 5_000_000; // bytes
		Dictionary<string, string[]> otherNames = new() { ["Roboto"] = ["Segoe UI", "Microsoft Sans Serif"], ["OpenMono"] = ["Consolas", "Courier New"] };
		foreach (FileInfo file in new DirectoryInfo("/fonts").GetFiles("*.ttf")) {
			var font = new Lazy<TtfFont>(() => new TtfFont(File.ReadAllBytes(file.FullName)));
			if (file.Length > LoadedAtOnce) {
				FontApi.Manager.RegisterFont(font, isFallback: true);
				continue;
			}
			string name = font.Value.FamilyName;
			foreach (string registered in (string[])[name, .. otherNames.GetValueOrDefault(name, [])])
				FontApi.Manager.RegisterFont(registered, new Lazy<TtfFont>(() => font.Value), FontStyleRequest.FromFont(font.Value));
		}
	}
}

/// <summary>WPF's dispatcher, whose work runs before each frame of the page.</summary>
sealed class PageDispatcher(Action<Func<bool>> loop, Func<bool> canLoop) : ILibreDispatcher
{
	readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
	bool isExitRequested;

	public int ManagedThreadId => dispatcher.Thread.ManagedThreadId;
	public bool CheckAccess() => dispatcher.CheckAccess();
	public void Post(Action callback) => dispatcher.BeginInvoke(DispatcherPriority.Normal, callback);
	public void RequestExit() => isExitRequested = true;

	public void Send(Action callback)
	{
		if (CheckAccess())
			callback();
		else
			dispatcher.Invoke(callback);
	}

	/// <summary>Application.DoEvents: one frame, so that the user sees something and can press a button.</summary>
	public void PumpOnce()
	{
		if (!canLoop())
			return;
		bool hasRun = false;
		loop(() => !hasRun && (hasRun = true));
	}

	public void Run(CancellationToken cancellationToken)
	{
		isExitRequested = false;
		RunNested(() => !isExitRequested, cancellationToken);
	}

	public void RunNested(Func<bool> continueCondition, CancellationToken cancellationToken)
	{
		loop(() => !cancellationToken.IsCancellationRequested && continueCondition());
		cancellationToken.ThrowIfCancellationRequested();
	}
}

/// <summary>For exceptions of the program's event handlers, which would go to the browser, where nobody sees them.</summary>
static class ProgramExceptions
{
	/// <summary>True after Application.SetUnhandledExceptionMode(ThrowException).</summary>
	static readonly PropertyInfo? endsProgram = typeof(System.Windows.Forms.NativeWindow).GetProperty("WndProcShouldBeDebuggable", BindingFlags.Static | BindingFlags.NonPublic);

	/// <summary>Application.ThreadException, or the dialog of Windows Forms if the program does not handle that.</summary>
	public static void Handle(Exception exception)
	{
		if (endsProgram?.GetValue(null) is true) {
			var thrown = ExceptionDispatchInfo.Capture(exception);
			Dispatcher.CurrentDispatcher.BeginInvoke(thrown.Throw); // To ProgramLauncher.
		} else
			System.Windows.Forms.Application.OnThreadException(exception);
	}
}

sealed class TimerService : ILibreTimerService
{
	public IDisposable Start(TimeSpan interval, bool repeating, Action callback) => new Registration(interval, repeating, callback);

	sealed class Registration : IDisposable
	{
		readonly DispatcherTimer timer;

		public Registration(TimeSpan interval, bool repeating, Action callback)
		{
			timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = interval };
			timer.Tick += (_, _) => {
				if (!repeating)
					timer.Stop();
				try {
					callback();
				} catch (Exception e) {
					ProgramExceptions.Handle(e);
				}
			};
			timer.Start();
		}

		public void Dispose() => timer.Stop();
	}
}

/// <summary>WPF's file dialogs, which are the browser's.</summary>
sealed class FileDialogService : ILibreFileDialogService
{
	public LibreFileDialogResult Show(in LibreFileDialogRequest request)
	{
		if (request.Kind == LibreFileDialogKind.SelectFolder) {
			var folders = new Microsoft.Win32.OpenFolderDialog { Title = request.Title, InitialDirectory = request.InitialDirectory };
			return new(folders.ShowDialog() == true, folders.FolderNames, request.FilterIndex, false);
		}
		Microsoft.Win32.FileDialog dialog = request.Kind == LibreFileDialogKind.SaveFile
			? new Microsoft.Win32.SaveFileDialog { OverwritePrompt = request.Options.HasFlag(LibreFileDialogOptions.OverwritePrompt) }
			: new Microsoft.Win32.OpenFileDialog { Multiselect = request.Options.HasFlag(LibreFileDialogOptions.MultiSelect) };
		dialog.Title = request.Title;
		dialog.InitialDirectory = request.InitialDirectory;
		dialog.DefaultExt = request.DefaultExtension;
		dialog.AddExtension = request.Options.HasFlag(LibreFileDialogOptions.AddExtension);
		dialog.Filter = string.Join('|', request.Filters.Select(filter => $"{filter.Name}|{string.Join(';', filter.Patterns)}"));
		dialog.FilterIndex = request.FilterIndex;
		if (request.SelectedPaths.Count > 0)
			dialog.FileName = request.SelectedPaths[0];
		return new(dialog.ShowDialog() == true, dialog.FileNames, dialog.FilterIndex, false);
	}
}

/// <summary>Drags within the program. Nothing comes in from outside or goes there.</summary>
sealed class DragDropService(PageDispatcher dispatcher, Desktop desktop) : ILibreDragDropService
{
	const int Buttons = 1 | 2 | 16, ControlKey = 8;
	readonly HashSet<LibreHandle> targets = [];
	bool isActive;

	public bool IsSupported => true;

	public void SetTargetEnabled(LibreHandle target, bool enabled)
	{
		if (enabled)
			targets.Add(target);
		else
			targets.Remove(target);
	}

	public LibreDragDropEffects DoDragDrop(LibreDragDropRequest request, ILibreDragDropSession session)
	{
		if (isActive)
			throw new InvalidOperationException("Something is dragged already.");
		LibreHandle target = default;
		LibreDragDropEffects effect = default, result = default;
		bool hasEnded = false;

		void Leave()
		{
			LibreHandle left = target;
			(target, effect) = (default, default);
			if (!left.IsNull)
				session.Leave(left);
		}

		void Take(LibrePoint point, int keys, bool isEscape)
		{
			if (hasEnded)
				return;
			LibreDragAction action = session.QueryContinue(keys, isEscape);
			if (isEscape || action == LibreDragAction.Cancel) {
				hasEnded = true;
				Leave();
				return;
			}
			LibreHandle hit = session.HitTest(point);
			if (!targets.Contains(hit))
				hit = default;
			LibreDragDropEffects wanted = Choose(request.AllowedEffects, keys);
			if (hit != target) {
				Leave();
				if (!hit.IsNull) {
					LibreDragTransition entered = session.Enter(hit, keys, point, wanted);
					(target, effect) = (entered.Target, entered.Effect & request.AllowedEffects);
				}
			} else if (!target.IsNull)
				effect = session.Over(target, keys, point, wanted) & request.AllowedEffects;
			session.GiveFeedback(effect);
			if (hasEnded || action != LibreDragAction.Drop && (keys & Buttons) != 0)
				return;
			hasEnded = true;
			if (!target.IsNull && effect != LibreDragDropEffects.None)
				result = session.Drop(target, keys, point, effect);
			else
				Leave();
		}

		isActive = true;
		desktop.Drag = Take;
		try {
			desktop.ContinueDrag();
			dispatcher.RunNested(() => !hasEnded, CancellationToken.None);
			return result & request.AllowedEffects;
		} finally {
			desktop.Drag = null;
			isActive = false;
		}
	}

	static LibreDragDropEffects Choose(LibreDragDropEffects allowed, int keys)
	{
		if ((keys & ControlKey) != 0 && allowed.HasFlag(LibreDragDropEffects.Copy))
			return LibreDragDropEffects.Copy;
		foreach (LibreDragDropEffects effect in (ReadOnlySpan<LibreDragDropEffects>)[LibreDragDropEffects.Move, LibreDragDropEffects.Copy, LibreDragDropEffects.Link]) {
			if (allowed.HasFlag(effect))
				return effect;
		}
		return LibreDragDropEffects.None;
	}
}
