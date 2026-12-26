using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.Host;

static class Program
{
	// Required, not cosmetic: the WinForms designer's BehaviorService creates an AdornerWindow,
	// whose OnHandleCreated calls SetAcceptDrops -> OLE RegisterDragDrop. On Microsoft WinForms
	// that throws ThreadStateException ("Current thread must be set to single thread apartment
	// (STA) mode before OLE calls can be made"), surfacing as an InvalidOperationException
	// "DragDrop registration did not succeed" that kills the child at the first design session.
	// LibreWinForms tolerated its absence because it does not go through real OLE, which is why
	// this only showed up once the Microsoft host was exercised. The WPF and WinUI hosts already
	// carry the same attribute.
	[STAThread]
	static int Main(string[] args)
	{
#if MICROSOFT_WINFORMS
		// Before the first control, as in the program that is designed. The surface is never shown, and without visual styles a native EDIT
		// control (TextBox, MaskedTextBox, the box of a NumericUpDown) draws nothing for DrawToBitmap then.
		System.Windows.Forms.Application.EnableVisualStyles();
#else
		// As ApplicationConfiguration.Initialize does in the program that is designed: it says where in a control its text stands. That method
		// enables visual styles as well, but those of LibreWinForms draw no check marks yet.
		System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
#endif
		// Microsoft WinForms designers need a pumping STA thread, which the DDP wait loop's own
		// thread is not (StreamJsonRpc dispatches on the thread pool). Keep the pump on Main and
		// move the wait loop to a worker, marshalling every RPC back here - the same split the WPF
		// surface host uses. LibreWinForms needs the same on every OS, because its ProGPU platform
		// backend binds every control and its dispatcher to the creating thread: the designer's clipboard
		// status query (Clipboard.GetDataObject while a load completes) posts to that dispatcher from the
		// RPC thread and waits for it, so a Main that is not pumping deadlocks session/open. The project
		// decides the backend, never the OS, so a LibreWinForms project is designed on Windows too.
		// See WinFormsHeadlessPump.
		using var pump = new WinFormsHeadlessPump();
		var exitCode = 0;
		var host = Task.Run(() => exitCode = DesignerChildHost.Run(args, "FormsDesigner.Host",
			token => new MultiDocumentDesignerHostService(token),
			afterShutdown: pump.Shutdown,
			rpcSynchronizationContext: pump.SynchronizationContext));
		pump.Run();
		host.GetAwaiter().GetResult();
		return exitCode;
	}
}
