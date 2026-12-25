using System.IO;
using System.Reflection;
using Android.App;
using Android.Content;
using LibreWPF.Hosting;

namespace OpenDevelop.Launchers.Android;

/// <summary>The process that runs one WPF design host and ends with it.</summary>
[Service(Name = "com.lextudio.opendevelop.DesignerService", Process = ":designer", Exported = false)]
public sealed class DesignerService : WorkerService
{
	protected override void Work()
	{
		string[] fonts = [.. LibreWpfEntry.Fonts.Distinct(StringComparer.Ordinal).Select(font => Path.Combine(IdeFiles.Folder, font))];
		IdeFiles.Method<Action<string, string[], Assembly>>("Android.Ide.DesignHost", "Run")(IdeFiles.Folder, fonts, typeof(DesignerService).Assembly);
	}

	internal static void Start(Context context) => Start(context, typeof(DesignerService));
}
