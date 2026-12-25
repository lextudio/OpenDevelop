using System.IO;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;

namespace OpenDevelop.Launchers;

/// <summary>Says why a form opens as text: the platform's package has no Windows Forms designer, which cannot run there.</summary>
static class DesignerNotice
{
	/// <param name="place">Such as "in a browser".</param>
	/// <param name="alsoXaml">Whether there is no designer for XAML either, which is said once.</param>
	public static void Connect(string place, bool alsoXaml = false) => SD.Workbench.ViewOpened += (_, e) => {
		if (e.Content.PrimaryFileName?.ToString() is not { } file)
			return;
		if (IsForm(file)) {
			SD.StatusBar.SetMessage($"The Windows Forms designer does not run {place}, so {Path.GetFileName(file)} is open as text.", highlighted: true);
		} else if (alsoXaml && Path.GetExtension(file).Equals(".xaml", StringComparison.OrdinalIgnoreCase)) {
			alsoXaml = false;
			SD.StatusBar.SetMessage($"The WPF designer does not run {place}, so {Path.GetFileName(file)} is open as text.", highlighted: true);
		}
	};

	/// <summary>Whether the designer wrote the other half of the class. Entity Framework's migrations have a file of that name too.</summary>
	static bool IsForm(string file)
	{
		string extension = Path.GetExtension(file);
		if (!extension.Equals(".cs", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".vb", StringComparison.OrdinalIgnoreCase))
			return false;
		string designer = Path.ChangeExtension(file, ".Designer" + extension);
		try {
			return File.Exists(designer) && File.ReadAllText(designer).Contains("InitializeComponent", StringComparison.OrdinalIgnoreCase);
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
			return false;
		}
	}
}
