using System;

namespace Debugger.AddIn
{
	/// <summary>An app started on a device with a debug agent inside, which the IDE reaches at a port of this computer. Disposing ends the app.</summary>
	public interface IDeviceDebugSession : IAsyncDisposable
	{
		/// <summary>"Android" or "iOS", for messages.</summary>
		string Platform { get; }

		/// <summary>The port of this computer that leads to the agent.</summary>
		int HostPort { get; }

		/// <summary>What the agent wants to be told before it obeys.</summary>
		string Token { get; }
	}
}
