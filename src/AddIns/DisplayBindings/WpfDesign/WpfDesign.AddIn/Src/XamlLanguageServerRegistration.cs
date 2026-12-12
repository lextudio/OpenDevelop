using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.LanguageServices.Xaml;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Languages;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>
	/// Registers the XAML language servers of the two WPF runtimes this addin designs, through the new API's language
	/// servers: profile-aware WinUiXaml.LanguageServer for Microsoft WPF and LibreWPF. Both are WPF markup, but they are
	/// separate runtimes with separate assemblies, so each has its own server reading only its own; the IDE routes each
	/// .xaml file to the server of its runtime (<see cref="LanguageServerRegistration.XamlRuntime"/>). The servers run on
	/// the .NET SDK chosen in Options.
	/// </summary>
	static class XamlLanguageServerRegistration
	{
		public static async Task RegisterAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			var log = ExtensionLog.For(typeof(XamlLanguageServerRegistration).Assembly);
			DotNetSdkSnapshot sdk = await extensibility.Workspaces().GetDotNetSdkAsync(cancellationToken);
			if (sdk == null) {
				log.Warn("WpfDesign: no .NET SDK; WPF XAML has no language service.");
				return;
			}
			foreach (var (runtime, folder, framework) in new[] {
				(XamlLanguageServers.MicrosoftWpf, "MicrosoftWpfXamlLanguageServer", "wpf"),
				(XamlLanguageServers.LibreWpf, "LibreWpfXamlLanguageServer", "librewpf"),
			}) {
				string server = XamlLanguageServers.FindDeployedServer(folder, "WinUiXaml.LanguageServer.dll");
				if (server == null) {
					log.Warn($"WpfDesign: WinUiXaml.LanguageServer.dll is not deployed; {runtime} XAML has no language service.");
					continue;
				}
				await extensibility.Languages().RegisterLanguageServerAsync(
					new LanguageServerRegistration("xaml", new[] { ".xaml" }, sdk.DotNetPath, new[] { "exec", server, "--framework", framework }) {
						XamlRuntime = runtime,
						WorkingDirectory = Path.GetDirectoryName(server),
					}, cancellationToken);
			}
		}
	}
}
