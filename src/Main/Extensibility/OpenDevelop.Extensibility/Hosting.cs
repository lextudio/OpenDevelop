using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.Extensibility.Hosting
{
	/// <summary>
	/// Implemented by the IDE, not by extensions: the services the API areas are built on. Every member may be called
	/// on any thread.
	/// </summary>
	public interface IExtensibilityHost
	{
		Task<bool> ShowPromptAsync(string message, PromptOptions options, CancellationToken cancellationToken);
	}

	/// <summary>For the IDE: creates the objects extensions see.</summary>
	public static class ExtensibilityHosting
	{
		public static OpenDevelopExtensibility CreateExtensibility(IExtensibilityHost host) => new OpenDevelopExtensibility(host);

		public static void AttachPart(ExtensionPart part, OpenDevelopExtensibility extensibility)
		{
			if (part == null)
				throw new ArgumentNullException(nameof(part));
			ExtensionPart.Attach(part, extensibility ?? throw new ArgumentNullException(nameof(extensibility)));
		}

		public static void InitializeServices(Extension extension, Microsoft.Extensions.DependencyInjection.IServiceCollection services)
		{
			if (extension == null)
				throw new ArgumentNullException(nameof(extension));
			extension.InitializeServices(services);
		}
	}
}
