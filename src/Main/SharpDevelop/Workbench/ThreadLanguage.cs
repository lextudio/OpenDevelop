using System;
using System.Globalization;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop.Workbench;

/// <summary>
/// Keeps the UI thread in the language chosen for the IDE. The resource service sets the culture of the thread, but inside the
/// async method behind OK of the Options dialog, and .NET gives the thread the old one back when that method ends. Everything
/// that reads a .resx by the culture of the thread (the dialogs of the decompiler, for example) then stayed in the language the
/// IDE was started in.
/// </summary>
static class ThreadLanguage
{
    /// <summary>
    /// Sets the culture again in an operation of its own, whose culture WPF keeps for the thread. If that runs while a dialog is
    /// still open, the code that opened the dialog may be async too, so once more after the dialog.
    /// </summary>
    public static void Keep(Dispatcher dispatcher)
    {
        dispatcher.BeginInvoke(new Action(() => {
            Set();
            if (ComponentDispatcher.IsThreadModal)
                ComponentDispatcher.LeaveThreadModal += AfterDialog;
        }));

        void AfterDialog(object sender, EventArgs e)
        {
            ComponentDispatcher.LeaveThreadModal -= AfterDialog;
            Keep(dispatcher);
        }
    }

    static void Set()
    {
        if (CultureInfo.DefaultThreadCurrentUICulture is { } language && !language.Equals(CultureInfo.CurrentUICulture))
            CultureInfo.CurrentUICulture = language;
    }
}
