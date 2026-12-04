using System;
using System.Net;
using System.Net.Sockets;

namespace ICSharpCode.AspNetCore;

public static class BrowserDebugPortAllocator
{
	public static int FindFreePort()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}
}
