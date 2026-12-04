using System;

namespace ICSharpCode.AspNetCore;

public static class BlazorInspectUriResolver
{
	public static bool TryResolve(AspNetCoreLaunchProfile profile, Uri browserWebSocket, out Uri proxyWebSocket)
	{
		proxyWebSocket = null;
		if (profile is null || browserWebSocket is null
			|| (!string.Equals(browserWebSocket.Scheme, "ws", StringComparison.OrdinalIgnoreCase)
				&& !string.Equals(browserWebSocket.Scheme, "wss", StringComparison.OrdinalIgnoreCase)))
			return false;
		var resolved = profile.GetInspectUri(browserWebSocket.ToString());
		if (!Uri.TryCreate(resolved, UriKind.Absolute, out var uri)
			|| (!string.Equals(uri.Scheme, "ws", StringComparison.OrdinalIgnoreCase)
				&& !string.Equals(uri.Scheme, "wss", StringComparison.OrdinalIgnoreCase)))
			return false;
		proxyWebSocket = uri;
		return true;
	}
}
