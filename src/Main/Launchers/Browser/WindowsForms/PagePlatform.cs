using System.IO;
using System.Reflection;
using LibreWinForms.Platform;
using ProGPU.Text;

namespace OpenDevelop.Launchers.Browser.WindowsForms;

/// <summary>What Windows Forms needs in a page, whoever shows it: the tab of a program (FormsPlatform), or the forms designer's host (FormsHost).</summary>
static class PagePlatform
{
	/// <summary>Before LibrePlatform.Register.</summary>
	public static void TakePlaceOfDesktop()
	{
		// The program's own start has registered the one for desktops, which has done nothing yet.
		FieldInfo registered = typeof(LibrePlatform).GetField("s_current", BindingFlags.Static | BindingFlags.NonPublic)
			?? throw new MissingFieldException(nameof(LibrePlatform), "s_current");
		registered.SetValue(null, null);
		// PictureBox: the browser has no WebRequest.
		AppContext.SetSwitch("System.Windows.Forms.PictureBox.UseWebRequest", false);
		RegisterFonts();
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
