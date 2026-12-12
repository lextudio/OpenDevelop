// DevFlow action used by tests/OpenDevelop.IntegrationTests to check which XAML language server a
// file is routed to: each XAML runtime has its own, and a file must never reach another's.

using System.IO;
using System.Text.Json;

using ICSharpCode.SharpDevelop.LanguageServices.Xaml;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.XamlBinding
{
	[DevFlowUIThread]
	public static class XamlLanguageServerDevFlowActions
	{
		[DevFlowAction("od.xaml.language-server", Description = "Which XAML language server serves a .xaml file: its runtime key, launch command and arguments (null server = no language service)")]
		public static string GetXamlLanguageServer(string fileName)
		{
			var key = XamlLanguageServers.ResolveKey(fileName);
			var spec = XamlLanguageServers.GetLaunchSpec(fileName);
			var arguments = spec?.Arguments;
			return JsonSerializer.Serialize(new {
				success = true,
				key,
				// The server assembly follows "exec"; the IDE adds "--workspace <folder>" (see XamlLanguageServers.GetLaunchSpec).
				server = arguments == null ? null : Path.GetFileName(ArgumentAfter(arguments, "exec")),
				workspace = arguments == null ? null : ArgumentAfter(arguments, "--workspace"),
				arguments,
			});
		}

		static string ArgumentAfter(System.Collections.Generic.IReadOnlyList<string> arguments, string name)
		{
			for (int i = 0; i + 1 < arguments.Count; i++)
				if (arguments[i] == name)
					return arguments[i + 1];
			return null;
		}
	}
}
