using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Settings;
using ICSharpCode.SharpDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>
/// The shared design surface every UI framework's visual designer uses, as an in-process OpenDevelop.Extensibility
/// extension: the designers import its assembly (<c>ICSharpCode.DesignerCanvas/ICSharpCode.DesignerCanvas.dll</c>).
/// </summary>
[Contribution]
public sealed class DesignerCanvasExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("ICSharpCode.DesignerCanvas", new System.Version(1, 0), "LeXtudio", "Designer Canvas",
			"The shared design surface used by every UI framework's visual designer."),
		RequiresInProcessHosting = true,
	};
}

/// <summary>The design surface's own shortcuts (undo, redo, delete, rename) for the Keyboard page of the Options dialog, and
/// the XAML dialects declared designers name, registered before any document opens.</summary>
[Contribution]
public sealed class DesignerCanvasStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Register the designer shortcuts and XAML dialects") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => {
			new RegisterDesignerKeyCommandsCommand().Run();
			ContributedXamlDesignerDisplayBinding.RegisterDeclaredDialects();
		});
}

/// <summary>The design surface's settings, on its Tools &gt; Options page; read synchronously here (in process).</summary>
public static class DesignerWindowChromeOptions
{
	/// <summary>On (the default): a designed window is previewed inside a title bar and frame. Off: only its client area.</summary>
	[Contribution]
	public static Setting<bool> ShowSetting { get; } = Setting.Boolean("ICSharpCode.DesignerCanvas.ShowWindowChrome",
		"Draw a title bar and frame around designed windows", true);

	/// <summary>Off (the default): a designed window's frame follows its UI framework's own platform - Windows 11 for
	/// WinForms, WPF and WinUI, the GNOME header bar for GTK. On: every frame looks like the IDE's operating system's.</summary>
	[Contribution]
	public static Setting<bool> FollowSystemSetting { get; } = Setting.Boolean("ICSharpCode.DesignerCanvas.WindowChromeFollowsSystem",
		"Draw designed windows' title bars in this operating system's style (instead of the UI framework's own)", false);

	/// <summary>The stored choice; the default when no IDE services are running (tests).</summary>
	public static bool FollowsSystem => Read(FollowSystemSetting);

	/// <summary>The stored choice; the default when no IDE services are running (tests).</summary>
	public static bool Show => Read(ShowSetting);

	static bool Read(Setting<bool> setting)
	{
		try {
			return setting.Parse(SD.PropertyService.Get<string>(SDExtensibilityHost.SettingKey(setting.Id), null));
		} catch (Exception) {
			return setting.DefaultValue;
		}
	}
}
