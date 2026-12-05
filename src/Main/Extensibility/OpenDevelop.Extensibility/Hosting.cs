using System;
using System.Collections.Generic;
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

		/// <summary>Opens a file (full path) in its default editor and activates it.</summary>
		Task OpenDocumentAsync(string path, CancellationToken cancellationToken);

		/// <summary>The editor text of an open file, otherwise the file on disk.</summary>
		Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken);

		/// <summary>The full paths of the open files, untitled ones excluded.</summary>
		Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken);

		/// <summary>Gets or creates the Output pad category <paramref name="displayName"/>.</summary>
		Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken);
	}

	/// <summary>Implemented by the IDE: where an output channel's text goes. <see cref="Write"/> is called from any thread.</summary>
	public interface IOutputChannelSink
	{
		void Write(string text);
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
