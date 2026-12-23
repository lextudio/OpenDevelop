using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Remoting
{
	/// <summary>
	/// Starts the hosts in which extensions run outside the IDE. The IDE asks its services for one when it starts; without
	/// one it starts the add-in host that is deployed next to it as a process.
	/// </summary>
	public interface IExtensionProcessStarter
	{
		/// <summary>False: every extension runs in the IDE's process.</summary>
		bool CanStart { get; }

		/// <summary>Starts a host for <paramref name="extension"/> and connects it, see <see cref="ExtensionProcessHost.Connect"/>.</summary>
		Task<ExtensionProcessHost> StartAsync(Assembly extension, IExtensibilityHost host, CancellationToken cancellationToken);
	}
}
