using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Build;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Remoting;
using StreamJsonRpc;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Services extensions share between processes (VS's brokered services): a [Contribution] with a name and a version, found
// by the IDE in the manifests, and a connection from client to service of their own.
public class SharedServiceTests
{
	static CancellationToken Ct => TestContext.Current.CancellationToken;

	public interface ICounterBase
	{
		Task<int> AddAsync(int value, CancellationToken cancellationToken);
	}

	public interface ICounter : ICounterBase
	{
		Task WaitAsync(CancellationToken cancellationToken);

		event EventHandler<int> Added;
	}

	public sealed class Counter : ICounter, IDisposable
	{
		public static int Disposed;
		public static int Cancelled;
		int total;

		[Contribution]
		public static BrokeredServiceConfiguration Service => new("tests.Counter", new Version(1, 3), typeof(Counter));

		public event EventHandler<int>? Added;

		public Task<int> AddAsync(int value, CancellationToken cancellationToken)
		{
			if (value < 0)
				throw new ArgumentOutOfRangeException(nameof(value), "only upwards");
			total += value;
			Added?.Invoke(this, total);
			return Task.FromResult(total);
		}

		public async Task WaitAsync(CancellationToken cancellationToken)
		{
			try {
				await Task.Delay(Timeout.Infinite, cancellationToken);
			} catch (OperationCanceledException) {
				Interlocked.Increment(ref Cancelled);
				throw;
			}
		}

		public void Dispose() => Interlocked.Increment(ref Disposed);
	}

	interface IHidden { }
	public interface IOther { }
	public sealed class Both : IOther, ICounterBase { public Task<int> AddAsync(int value, CancellationToken cancellationToken) => Task.FromResult(0); }
	sealed class HiddenOnly : IHidden { }

	[Fact]
	public void AConfiguration_NamesItsContract()
	{
		BrokeredServiceConfiguration service = Counter.Service;
		Assert.Equal(("tests.Counter", new Version(1, 3), typeof(ICounter), typeof(Counter)), (service.Name, service.Version, service.Contract, service.ImplementationType));
		Assert.Null(service.HostContribution);
		Assert.Throws<ArgumentException>(() => new BrokeredServiceConfiguration("x", new Version(1, 0), typeof(Both)));
		Assert.Equal(typeof(IOther), new BrokeredServiceConfiguration("x", new Version(1, 0), typeof(IOther), typeof(Both)).Contract);
		Assert.Throws<ArgumentException>(() => new BrokeredServiceConfiguration("x", new Version(1, 0), typeof(HiddenOnly)));
		Assert.Throws<ArgumentException>(() => new BrokeredServiceConfiguration("x", new Version(1, 0), typeof(IOther), typeof(Counter)));
		Assert.Throws<ArgumentException>(() => new BrokeredServiceConfiguration(" ", new Version(1, 0), typeof(Counter)));
	}

	[Fact]
	public void TheManifest_ListsTheService()
	{
		XElement addIn = AddInManifestGenerator.Generate(typeof(Counter).Assembly).Root!;
		XElement path = Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == BrokeredServiceDescriptor.Path);
		XElement codon = Assert.Single(path.Elements("BrokeredService"), c => (string?)c.Attribute("name") == "tests.Counter");
		Assert.Equal(("1.3", typeof(ICounter).FullName, typeof(Counter).FullName), ((string?)codon.Attribute("version"), (string?)codon.Attribute("contract"), (string?)codon.Attribute("class")));
	}

	static BrokeredServiceDescriptor Descriptor(string version, Type type, Type contract) => new("tests.Counter", Version.Parse(version), contract.FullName!, () => type);

	[Fact]
	public void AClient_GetsTheHighestServiceOfItsMajorVersion()
	{
		var services = new[] { "1.0", "1.3", "1.2", "2.0" }.Select(v => Descriptor(v, typeof(Counter), typeof(ICounter))).ToArray();
		Assert.Same(services[1], BrokeredServiceDescriptor.Find(services, "tests.Counter", new Version(1, 1)));
		Assert.Same(services[3], BrokeredServiceDescriptor.Find(services, "tests.Counter", new Version(2, 0)));
		Assert.Null(BrokeredServiceDescriptor.Find(services, "tests.Counter", new Version(1, 4)));
		Assert.Null(BrokeredServiceDescriptor.Find(services, "tests.counter", new Version(1, 0)));
	}

	// A service many extensions offer: each one's, in their order, without the one that does not start.
	[Fact]
	public async Task AClient_GetsEveryServiceThatStarts()
	{
		var services = new[] { "1.2", "2.0", "1.0", "1.4", "1.3" }.Select(v => Descriptor(v, typeof(Counter), typeof(ICounter))).ToArray();
		Assert.Equal(new[] { "1.2", "1.4", "1.3" }, BrokeredServiceDescriptor.FindAll(services, "tests.Counter", new Version(1, 1)).Select(s => s.Version.ToString()));

		var failed = new List<string>();
		var pipes = await BrokeredServiceDescriptor.ServeAllAsync(
			BrokeredServiceDescriptor.FindAll(services, "tests.Counter", new Version(1, 1)),
			async (service, ct) => {
				await Task.Delay(service.Version.Minor == 2 ? 50 : 0, ct);
				return service.Version.Minor == 4 ? throw new InvalidOperationException("no") : BrokeredServicePipe.Serve(typeof(ICounter), new Counter());
			},
			(service, ex) => failed.Add(service.Version + " " + ex.Message), Ct);
		Assert.Equal(new[] { "1.4 no" }, failed);
		// The process of the first one has ended since.
		var proxies = await BrokeredServicePipe.ConnectAllAsync(typeof(ICounter), pipes.Prepend("no-such-pipe").ToArray(), Ct);
		Assert.Equal(2, proxies.Count);
		Assert.Equal(new[] { 1, 5 }, new[] { await ((ICounter)proxies[0]).AddAsync(1, Ct), await ((ICounter)proxies[1]).AddAsync(5, Ct) });
		foreach (object proxy in proxies)
			((IDisposable)proxy).Dispose();
	}

	[Fact]
	public async Task AServiceThatDoesNotFinishStarting_IsLeftOut()
	{
		var services = new[] { "1.0", "1.1" }.Select(v => Descriptor(v, typeof(Counter), typeof(ICounter))).ToArray();
		var failed = new List<string>();
		var pipes = await BrokeredServiceDescriptor.ServeAllAsync(services,
			(service, ct) => service.Version.Minor == 0 ? new TaskCompletionSource<string>().Task : Task.FromResult("pipe"),
			(service, ex) => failed.Add(service.Version + " " + ex.GetType().Name), Ct, TimeSpan.FromMilliseconds(100));
		Assert.Equal(new[] { "pipe" }, pipes);
		Assert.Equal(new[] { "1.0 TimeoutException" }, failed);
	}

	/// <summary>Offers one service the way the IDE does; everything else is unsupported.</summary>
	public class ServiceHost : DispatchProxy
	{
		public Func<string, Version, CancellationToken, Task<string?>> Open = null!;

		public static IExtensibilityHost Create(Func<string, Version, CancellationToken, Task<string?>> open)
		{
			var host = Create<IExtensibilityHost, ServiceHost>();
			((ServiceHost)(object)host).Open = open;
			return host;
		}

		protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch {
			nameof(IExtensibilityHost.OpenBrokeredServiceAsync) => Open((string)args![0]!, (Version)args[1]!, (CancellationToken)args[2]!),
			nameof(IExtensibilityHost.GetBrokeredServiceAsync) => ConnectAsync((Type)args![0]!, (string)args[1]!, (Version)args[2]!, (CancellationToken)args[3]!),
			_ => throw new NotSupportedException(method.Name),
		};

		async Task<object?> ConnectAsync(Type contract, string name, Version version, CancellationToken ct)
			=> await Open(name, version, ct) is { } pipe ? await BrokeredServicePipe.ConnectAsync(contract, pipe, ct) : null;
	}

	/// <summary>Offers in-process services from a table; everything else is unsupported.</summary>
	public class InProcessHost : DispatchProxy
	{
		public IReadOnlyDictionary<Type, object> Services = null!;

		public static IExtensibilityHost Create(IReadOnlyDictionary<Type, object> services)
		{
			var host = Create<IExtensibilityHost, InProcessHost>();
			((InProcessHost)(object)host).Services = services;
			return host;
		}

		protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch {
			nameof(IExtensibilityHost.GetInProcessServiceAsync) => Task.FromResult(Services.GetValueOrDefault((Type)args![0]!)),
			_ => throw new NotSupportedException(method.Name),
		};
	}

	// An in-process service without a name: every caller gets the IDE's one instance, not a proxy, and a host that has no
	// in-process services (an extension in its own process) gives null.
	[Fact]
	public async Task AnInProcessService_IsTheIdesOneInstance()
	{
		var counter = new Counter();
		BrokeredServices services = ExtensibilityHosting.CreateExtensibility(
			InProcessHost.Create(new Dictionary<Type, object> { [typeof(ICounter)] = counter })).Services();
		Assert.Same(counter, await services.GetServiceAsync<ICounter>(Ct));
		Assert.Same(counter, await services.GetServiceAsync<ICounter>(Ct));
		Assert.Null(await services.GetServiceAsync<IOther>(Ct));
		await Assert.ThrowsAsync<ArgumentException>(() => services.GetServiceAsync<Counter>(Ct));

		BrokeredServices remote = ExtensibilityHosting.CreateExtensibility(new ExtensionToolWindowTests.NullHost()).Services();
		Assert.Null(await remote.GetServiceAsync<ICounter>(Ct));
	}

	// An in-process extension's service: each client gets an instance, with inherited methods, events, exceptions and
	// cancellation, and it goes with its client.
	[Fact]
	public async Task EachClient_HasAnInstanceOfItsOwn_UntilItDisposesTheProxy()
	{
		var factory = new ExtensionCommandFactory(new ExtensionToolWindowTests.NullHost(), _ => null!, work => Task.Run(work), _ => { });
		BrokeredServiceDescriptor counter = Descriptor("1.3", typeof(Counter), typeof(ICounter));
		IExtensibilityHost host = ServiceHost.Create((name, version, ct) => BrokeredServiceDescriptor.Find(new[] { counter }, name, version) is { } found
			? factory.ServeBrokeredServiceAsync(found, ct)! : Task.FromResult<string?>(null));
		BrokeredServices services = ExtensibilityHosting.CreateExtensibility(host).Services();
		Assert.Null(await services.GetServiceAsync<ICounter>("tests.Missing", new Version(1, 0), Ct));
		await Assert.ThrowsAsync<ArgumentException>(() => services.GetServiceAsync<Counter>("tests.Counter", new Version(1, 0), Ct));

		int disposed = Volatile.Read(ref Counter.Disposed);
		ICounter first = (await services.GetServiceAsync<ICounter>("tests.Counter", new Version(1, 0), Ct))!;
		ICounter second = (await services.GetServiceAsync<ICounter>("tests.Counter", new Version(1, 0), Ct))!;
		var added = new TaskCompletionSource<int>();
		first.Added += (_, total) => added.TrySetResult(total);
		Assert.Equal(5, await first.AddAsync(5, Ct));
		Assert.Equal(5, await added.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct));
		Assert.Equal(1, await second.AddAsync(1, Ct));
		Assert.Contains("only upwards", (await Assert.ThrowsAsync<RemoteInvocationException>(() => first.AddAsync(-1, Ct))).Message);
		Assert.Equal(7, await first.AddAsync(2, Ct));
		using (var cancel = new CancellationTokenSource()) {
			Task waiting = first.WaitAsync(cancel.Token);
			cancel.Cancel();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
		}
		((IDisposable)first).Dispose();
		for (int i = 0; i < 500 && Volatile.Read(ref Counter.Disposed) == disposed; i++)
			await Task.Delay(20, Ct);
		Assert.Equal(disposed + 1, Volatile.Read(ref Counter.Disposed));
		Assert.Equal(2, await second.AddAsync(1, Ct));
		((IDisposable)second).Dispose();
	}
}
