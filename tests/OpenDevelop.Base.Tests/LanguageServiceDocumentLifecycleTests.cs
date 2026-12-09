using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The registry relays "the editor closed this file" to the service that owns it, and only to a
/// service that asked for it (<see cref="ILanguageServiceDocumentLifecycle"/>).</summary>
public sealed class LanguageServiceDocumentLifecycleTests
{
	[Fact]
	public void NotifyDocumentClosed_ReachesTheServiceRegisteredForTheExtension()
	{
		var registry = new LanguageServiceRegistry();
		var service = new FakeLanguageService();
		var other = new FakeLanguageService();
		registry.RegisterExtension(".ui", service);
		registry.RegisterExtension(".po", other);

		registry.NotifyDocumentClosed("/project/Main.ui");

		Assert.Equal(new[] { "/project/Main.ui" }, service.ClosedFiles);
		Assert.Empty(other.ClosedFiles);
	}

	[Fact]
	public void NotifyDocumentClosed_IgnoresUnregisteredAndExtensionlessFiles_AndServicesWithoutTheCapability()
	{
		var registry = new LanguageServiceRegistry();
		registry.RegisterExtension(".cs", NoOpLanguageService.Instance);
		registry.NotifyDocumentClosed("/project/Readme");
		registry.NotifyDocumentClosed("/project/other.xyz");
		registry.NotifyDocumentClosed("/project/Program.cs");   // a service without the capability: nothing to call, nothing thrown
		registry.NotifyDocumentClosed("");
	}

	// The bindings register from startup commands that run in parallel: an unsynchronised table lost languages for the whole session.
	[Fact]
	public void RegisterExtension_FromParallelStartupCommands_KeepsEveryLanguage()
	{
		for (int round = 0; round < 50; round++) {
			var registry = new LanguageServiceRegistry();
			var services = Enumerable.Range(0, 200).Select(_ => new FakeLanguageService()).ToArray();

			Parallel.For(0, services.Length, i => registry.RegisterExtension(".x" + i, services[i]));

			for (int i = 0; i < services.Length; i++) {
				Assert.True(registry.TryGetService("/project/a.x" + i, out var service));
				Assert.Same(services[i], service);
			}
		}
	}

	[Fact]
	public void DisposingARegistration_KeepsALaterOneForTheSameExtension()
	{
		var registry = new LanguageServiceRegistry();
		var later = new FakeLanguageService();
		IDisposable first = registry.RegisterExtension(".ui", new FakeLanguageService());
		IDisposable second = registry.RegisterExtension(".ui", later);

		first.Dispose();
		Assert.True(registry.TryGetService("/project/Main.ui", out var service));
		Assert.Same(later, service);

		second.Dispose();
		Assert.False(registry.TryGetService("/project/Main.ui", out _));
	}
}
