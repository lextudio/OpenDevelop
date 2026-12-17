using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// A service an extension offers to other extensions ([Contribution] static property), as VisualStudio.Extensibility's
	/// BrokeredServiceConfiguration: an interface and the class implementing it. There are two kinds:
	/// <list type="bullet">
	/// <item>One with a name and a version is shared between processes, as in VS: any extension, in its own process or in the
	/// IDE's, gets a proxy for the interface (<see cref="BrokeredServices.GetServiceAsync{T}"/>), and each client an instance
	/// of its own.</item>
	/// <item>One without is an object in the IDE process, created once on first use: other in-process extensions reference the
	/// interface's assembly and get it with <see cref="BrokeredServices.GetServiceAsync{T}(CancellationToken)"/>.</item>
	/// </list>
	/// </summary>
	public sealed class BrokeredServiceConfiguration
	{
		/// <summary>An object in the IDE process, offered by an in-process extension to others.</summary>
		/// <param name="contract">The public interface offered: the extension's own, or an IDE service interface it implements
		/// (such as <c>IEditorControlService</c>).</param>
		/// <param name="implementationType">The class implementing it, with a public parameterless constructor.</param>
		public BrokeredServiceConfiguration(Type contract, Type implementationType)
		{
			if (implementationType == null)
				throw new ArgumentNullException(nameof(implementationType));
			// The same rules as a service contract.
			HostContribution = HostContribution.ServiceContract(contract, implementationType);
			Contract = contract;
			ImplementationType = implementationType;
		}

		/// <summary>A service shared between processes whose interface is the one public interface <paramref name="implementationType"/> implements.</summary>
		/// <inheritdoc cref="BrokeredServiceConfiguration(string, Version, Type, Type)"/>
		public BrokeredServiceConfiguration(string name, Version version, Type implementationType)
			: this(name, version, OnlyContractOf(implementationType), implementationType)
		{
		}

		/// <summary>A service shared between processes.</summary>
		/// <param name="name">The service's name, unique in the IDE, such as <c>MyCompany.MyExtension.Formatter</c>.</param>
		/// <param name="version">Its version. Clients that ask for an earlier minor version of the same major version get it too.</param>
		/// <param name="contract">Its public interface, which clients have too (usually from an assembly shared as a NuGet
		/// package). Its methods return Task, Task&lt;T&gt;, ValueTask or ValueTask&lt;T&gt;, with a CancellationToken last, and
		/// its parameters and results can be serialized as JSON; it has no properties.</param>
		/// <param name="implementationType">The class implementing it. Its constructor may take the extension's services; an
		/// instance that is IDisposable is disposed when its client disposes the proxy or its process ends.</param>
		public BrokeredServiceConfiguration(string name, Version version, Type contract, Type implementationType)
		{
			if (string.IsNullOrWhiteSpace(name))
				throw new ArgumentException("A shared service needs a name.", nameof(name));
			Name = name;
			Version = version ?? throw new ArgumentNullException(nameof(version));
			Contract = contract ?? throw new ArgumentNullException(nameof(contract));
			ImplementationType = implementationType ?? throw new ArgumentNullException(nameof(implementationType));
			if (!contract.IsInterface || !contract.IsVisible)
				throw new ArgumentException("A service contract is a public interface: " + contract.FullName, nameof(contract));
			if (!contract.IsAssignableFrom(implementationType) || implementationType.IsAbstract)
				throw new ArgumentException(implementationType.FullName + " is not a class implementing " + contract.FullName, nameof(implementationType));
		}

		static Type OnlyContractOf(Type implementationType)
		{
			if (implementationType == null)
				throw new ArgumentNullException(nameof(implementationType));
			Type[] contracts = implementationType.GetInterfaces().Where(i => i.IsVisible && i != typeof(IDisposable) && i != typeof(IAsyncDisposable)).ToArray();
			// An interface others extend comes with them.
			Type[] own = contracts.Where(c => !contracts.Any(other => other != c && c.IsAssignableFrom(other))).ToArray();
			return own.Length == 1 ? own[0]
				: throw new ArgumentException($"{implementationType.FullName} implements {own.Length} public interfaces; name the service's contract.", nameof(implementationType));
		}

		/// <summary>The name of a service shared between processes; null for an object in the IDE process.</summary>
		public string? Name { get; }

		/// <summary>The version of a service shared between processes; null for an object in the IDE process.</summary>
		public Version? Version { get; }

		public Type Contract { get; }

		public Type ImplementationType { get; }

		/// <summary>For an object in the IDE process, the equivalent host contribution, which the manifest generator writes; otherwise null.</summary>
		public HostContribution? HostContribution { get; }
	}

	/// <summary>The services extensions share between processes (VS's service broker); see <see cref="BrokeredServiceConfiguration"/>.</summary>
	public sealed class BrokeredServices
	{
		readonly OpenDevelopExtensibility extensibility;

		internal BrokeredServices(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>
		/// A proxy for the service <paramref name="name"/>, whose extension is started if necessary; null when no installed
		/// extension offers it. Each call gives a connection and an instance of its own: dispose the proxy when done
		/// (<c>(service as IDisposable)?.Dispose()</c>). Its methods run in the offering extension's process; an exception
		/// there comes back as StreamJsonRpc's RemoteInvocationException, and a lost process as its ConnectionLostException.
		/// </summary>
		/// <typeparam name="T">The service's public interface, with the methods of the offering extension's one.</typeparam>
		/// <param name="version">The version needed: a service of the same major version that is at least this one serves it,
		/// the highest if there are several.</param>
		public async Task<T?> GetServiceAsync<T>(string name, Version version, CancellationToken cancellationToken) where T : class
		{
			if (string.IsNullOrWhiteSpace(name))
				throw new ArgumentException("A service name is required.", nameof(name));
			if (version == null)
				throw new ArgumentNullException(nameof(version));
			if (!typeof(T).IsInterface || !typeof(T).IsVisible)
				throw new ArgumentException("A service contract is a public interface: " + typeof(T).FullName, nameof(T));
			return (T?)await extensibility.Host.GetBrokeredServiceAsync(typeof(T), name, version, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>
		/// Proxies for every service <paramref name="name"/> that serves <paramref name="version"/>, in the order their
		/// extensions are installed: for a service that many extensions offer, each adding something of its own. Their
		/// extensions are started if necessary; one that does not start is left out and reported by the IDE. Dispose each
		/// proxy when done, see <see cref="GetServiceAsync{T}(string, Version, CancellationToken)"/>.
		/// </summary>
		/// <typeparam name="T">The services' public interface.</typeparam>
		public async Task<IReadOnlyList<T>> GetServicesAsync<T>(string name, Version version, CancellationToken cancellationToken) where T : class
		{
			if (string.IsNullOrWhiteSpace(name))
				throw new ArgumentException("A service name is required.", nameof(name));
			if (version == null)
				throw new ArgumentNullException(nameof(version));
			if (!typeof(T).IsInterface || !typeof(T).IsVisible)
				throw new ArgumentException("A service contract is a public interface: " + typeof(T).FullName, nameof(T));
			var services = await extensibility.Host.GetBrokeredServicesAsync(typeof(T), name, version, cancellationToken).ConfigureAwait(false);
			return services.Cast<T>().ToArray();
		}

		/// <summary>
		/// The object in the IDE process an in-process extension offers as <typeparamref name="T"/> (a
		/// <see cref="BrokeredServiceConfiguration"/> without a name): the same instance for every caller, and not a proxy, so
		/// nothing to dispose. Null when no extension offers it, or when the caller runs in a process of its own.
		/// </summary>
		/// <typeparam name="T">The service's public interface.</typeparam>
		public async Task<T?> GetServiceAsync<T>(CancellationToken cancellationToken) where T : class
		{
			if (!typeof(T).IsInterface || !typeof(T).IsVisible)
				throw new ArgumentException("A service contract is a public interface: " + typeof(T).FullName, nameof(T));
			return await extensibility.Host.GetInProcessServiceAsync(typeof(T), cancellationToken).ConfigureAwait(false) as T;
		}
	}

	public static class BrokeredServicesExtensions
	{
		/// <summary>The services extensions share between processes.</summary>
		public static BrokeredServices Services(this OpenDevelopExtensibility extensibility)
			=> new BrokeredServices(extensibility ?? throw new ArgumentNullException(nameof(extensibility)));
	}
}
