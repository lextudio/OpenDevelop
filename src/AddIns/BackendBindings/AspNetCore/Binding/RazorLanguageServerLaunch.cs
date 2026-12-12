using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Languages;

namespace ICSharpCode.AspNetCore.AddIn;

internal static class RazorLanguageServerLaunch
{
	/// <summary>
	/// The IDE's process can carry these values for its in-process MSBuild. A Razor server must use the explicit selected
	/// host, not a different inherited SDK root.
	/// </summary>
	internal static readonly string[] RemovedEnvironmentVariables = {
		"DOTNET_ROOT", "DOTNET_ROOT(x86)", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64", "DOTNET_HOST_PATH",
		"MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET",
		"MSBUILD_NUGET_PATH", "MSBuildEnableWorkloadResolver"
	};

	/// <summary>
	/// The Razor server for .razor and .cshtml: started in each file's workspace (one server per workspace), with the
	/// bridge answering its HTML requests and notifications.
	/// </summary>
	public static (LanguageServerRegistration Registration, ILanguageServerClient Client) Create(RazorLanguageServerPayload payload, string dotnet, string logs, RazorHtmlBridge bridge)
	{
		if (payload == null) throw new ArgumentNullException(nameof(payload));
		if (bridge == null) throw new ArgumentNullException(nameof(bridge));
		// The workspace is only the server's working directory, which the IDE sets per file (StartsInWorkspace).
		var start = payload.CreateStartInfo(dotnet, AppContext.BaseDirectory, logs);
		var requests = bridge.CreateHandlers();
		var notifications = bridge.CreateNotificationHandlers();
		var registration = new LanguageServerRegistration("razor", new[] { ".razor", ".cshtml" }, start.FileName, start.ArgumentList.ToArray()) {
			StartsInWorkspace = true,
			EnvironmentVariablesToRemove = RemovedEnvironmentVariables,
			SupportsCompletionSnippets = true,
			ClientRequests = requests.Keys.ToArray(),
			ClientNotifications = notifications.Keys.ToArray(),
		};
		return (registration, new Client(requests, notifications));
	}

	/// <summary>The bridge's handlers, behind the new API's JSON text.</summary>
	sealed class Client(IReadOnlyDictionary<string, Func<JsonElement, CancellationToken, Task<JsonElement?>>> requests,
		IReadOnlyDictionary<string, Action<JsonElement>> notifications) : ILanguageServerClient
	{
		public async Task<string?> HandleRequestAsync(string method, string parametersJson, CancellationToken cancellationToken)
		{
			if (!requests.TryGetValue(method, out var handler)) return null;
			using var parameters = JsonDocument.Parse(parametersJson);
			var result = await handler(parameters.RootElement.Clone(), cancellationToken).ConfigureAwait(false);
			return result?.GetRawText();
		}

		public void HandleNotification(string method, string parametersJson)
		{
			if (!notifications.TryGetValue(method, out var handler)) return;
			using var parameters = JsonDocument.Parse(parametersJson);
			handler(parameters.RootElement.Clone());
		}
	}
}
