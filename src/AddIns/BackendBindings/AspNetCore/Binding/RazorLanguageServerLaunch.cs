using System;
using System.Linq;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>Creates the LSP transport specification from the validated Razor payload contract.</summary>
internal static class RazorLanguageServerLaunch
{
	public static LspServerLaunchSpec Create(RazorLanguageServerPayload payload, string dotnet, string workspace, string logs, RazorHtmlBridge bridge)
	{
		if (payload == null) throw new ArgumentNullException(nameof(payload));
		if (bridge == null) throw new ArgumentNullException(nameof(bridge));
		var start = payload.CreateStartInfo(dotnet, workspace, logs);
		var removed = new[] {
			"DOTNET_ROOT", "DOTNET_ROOT(x86)", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64", "DOTNET_HOST_PATH",
			"MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET",
			"MSBUILD_NUGET_PATH", "MSBuildEnableWorkloadResolver"
		};
		return new LspServerLaunchSpec("razor", start.FileName, start.WorkingDirectory, start.ArgumentList.ToArray()) {
			ClientRequestHandlers = bridge.CreateHandlers(),
			ClientNotificationHandlers = bridge.CreateNotificationHandlers(),
			EnvironmentVariablesToRemove = removed
			, SupportsCompletionSnippets = true
		};
	}
}
