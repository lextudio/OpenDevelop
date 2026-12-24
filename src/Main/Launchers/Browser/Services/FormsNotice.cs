using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Says why a form opens as text: the page is packed without the Windows Forms designer, which cannot run there.</summary>
static class FormsNotice
{
	public static void Connect() => SD.Workbench.ViewOpened += (_, e) => {
		if (e.Content.PrimaryFileName?.ToString() is { } file && IsForm(file))
			SD.StatusBar.SetMessage($"The Windows Forms designer does not run in a browser, so {Path.GetFileName(file)} is open as text.", highlighted: true);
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
