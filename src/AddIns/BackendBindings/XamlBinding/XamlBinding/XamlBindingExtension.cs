using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;

namespace ICSharpCode.XamlBinding
{
	/// <summary>
	/// The language binding of .xaml files, written against OpenDevelop.Extensibility; unrelated to the WPF designer.
	/// AvalonEdit's XML highlighting already covers .xaml; completion, outline and go to definition come from the XAML
	/// language server (the profile-aware WinAppVSCE server) through the IDE's LSP client, which
	/// <see cref="StartXamlLanguageServiceCommand"/> registers. It runs in the IDE's process: its language binding derives
	/// from the XML editor's.
	/// </summary>
	[Contribution]
	public sealed class XamlBindingExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.XamlBinding", new Version(1, 0), "Siegfried Pammer", "XAML Binding",
				"AvalonEdit XML/XAML syntax highlighting and file-type registration for .xaml files."),
			RequiresInProcessHosting = true,
		};

		/// <summary>.xaml files: in the file dialogs, with the XML icon, and served by the XAML language server for
		/// completion (the outline is <see cref="XamlOutlineExtension"/>'s).</summary>
		[Contribution]
		public static FileType Xaml { get; } = new("Xaml", "Xaml files", ".xaml") {
			MimeType = "text/xml",
			Icon = "FileIcons.XmlIcon",
			UsesLanguageServer = true,
			UsesLanguageServerOutline = false,
		};

		/// <summary>XML formatting and editing behavior for .xaml files.</summary>
		[Contribution]
		public static HostContribution LanguageBinding { get; } = HostContribution.LanguageBinding(typeof(XamlLanguageBinding), ".xaml");
	}

	/// <summary>Registers the XAML language server at startup; loading the assembly also lets DevFlow find its actions.</summary>
	[Contribution]
	public sealed class StartXamlLanguageServiceCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Start the XAML language service") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			new RegisterXamlLanguageServiceCommand().Run();
			return Task.CompletedTask;
		}
	}
}
