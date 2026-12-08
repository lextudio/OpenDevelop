using System;
using Microsoft.Extensions.DependencyInjection;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// Marks a class or static property that the IDE discovers as a contribution of an extension
	/// (an <see cref="Extension"/>, a <see cref="Commands.Command"/>, ...).
	/// </summary>
	[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, Inherited = false)]
	public sealed class ContributionAttribute : Attribute
	{
	}

	/// <summary>
	/// The entry point of an extension. Each extension assembly has exactly one class deriving from it.
	/// </summary>
	public abstract class Extension
	{
		/// <summary>Describes the extension.</summary>
		public virtual ExtensionConfiguration? ExtensionConfiguration => null;

		/// <summary>
		/// Registers the extension's own services. Contribution classes (commands and so on) receive them through
		/// constructor injection. The host has already registered <see cref="OpenDevelopExtensibility"/>.
		/// </summary>
		protected internal virtual void InitializeServices(IServiceCollection serviceCollection)
		{
		}
	}

	/// <summary>Configuration of an <see cref="Extension"/>.</summary>
	public sealed class ExtensionConfiguration
	{
		public ExtensionMetadata? Metadata { get; init; }

		/// <summary>
		/// False (the default): the IDE runs the extension in an add-in host process, so a crash or a hang there
		/// cannot take the IDE down. True: the extension is loaded into the IDE process. Read from an uninitialized
		/// instance, like the rest of the configuration.
		/// </summary>
		public bool RequiresInProcessHosting { get; init; }

		/// <summary>
		/// When the extension needs to be loaded (VS's LoadedWhen). OpenDevelop already starts an extension's add-in
		/// host only when one of its contributions is first used, so the constraint is kept as metadata; null (the
		/// default) means the same as in VS: no constraint of its own.
		/// </summary>
		public ActivationConstraint? LoadedWhen { get; init; }
	}

	/// <summary>Identity and description of an extension.</summary>
	public sealed class ExtensionMetadata
	{
		public ExtensionMetadata(string id, Version version, string publisherName, string displayName, string? description = null)
		{
			Id = id ?? throw new ArgumentNullException(nameof(id));
			Version = version ?? throw new ArgumentNullException(nameof(version));
			PublisherName = publisherName ?? throw new ArgumentNullException(nameof(publisherName));
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
			Description = description;
		}

		public string Id { get; }
		public Version Version { get; }
		public string PublisherName { get; }
		public string DisplayName { get; }
		public string? Description { get; }

		/// <summary>
		/// The operating systems the extension can be installed on; null (the default) means every one the IDE runs on.
		/// The IDE refuses to install the package anywhere else and, should the files get there another way, does not
		/// load it. The counterpart of VisualStudio.Extensibility's <c>InstallationTargetArchitecture</c>, for an IDE
		/// that runs on more than one operating system.
		/// </summary>
		public OperatingSystems? InstallationTargetOperatingSystems { get; init; }
	}

	/// <summary>The operating systems of <see cref="ExtensionMetadata.InstallationTargetOperatingSystems"/>.</summary>
	[Flags]
	public enum OperatingSystems
	{
		None = 0,
		Windows = 1,
		MacOS = 2,
		Linux = 4,
	}
}
