using System;
using System.Threading;
using System.Threading.Tasks;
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
	/// The entry point of an extension. Each extension assembly has exactly one class deriving from it. The host creates
	/// it when the extension is first used and, as VisualStudio.Extensibility does, disposes it when it shuts the
	/// extension down.
	/// </summary>
	public abstract class Extension : IDisposable
	{
		readonly CancellationTokenSource shutdown = new();
		int ended;

		// The configuration getters are read from an uninitialized instance, whose field initializers never ran: only
		// members the host calls on a running extension may use the fields.

		/// <summary>Describes the extension.</summary>
		public virtual ExtensionConfiguration? ExtensionConfiguration => null;

		/// <summary>
		/// Registers the extension's own services. Contribution classes (commands and so on) receive them through
		/// constructor injection. The host has already registered <see cref="OpenDevelopExtensibility"/>.
		/// </summary>
		protected internal virtual void InitializeServices(IServiceCollection serviceCollection)
		{
		}

		/// <summary>
		/// Called once, on a background thread, after the extension's services have been built (VS's
		/// <c>ExtensionCore.OnInitializedAsync</c>). Contributions do not wait for it, and a failure is reported without
		/// stopping them, so anything a contribution cannot do without belongs in its own <c>InitializeAsync</c>.
		/// </summary>
		/// <param name="extensibility">The entry point to the IDE's API areas.</param>
		/// <param name="cancellationToken">Cancelled when the extension is shut down; the same as <see cref="ShutdownToken"/>.</param>
		protected virtual Task OnInitializedAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken) => Task.CompletedTask;

		/// <summary>
		/// Cancelled when the host shuts the extension down, before its parts and the extension itself are disposed: at the
		/// IDE's exit, and for an extension in its own process also when the IDE ends that process.
		/// </summary>
		protected CancellationToken ShutdownToken => shutdown.Token;

		/// <summary>The extension's services, as its contributions receive them; available from <see cref="OnInitializedAsync"/> on.</summary>
		protected IServiceProvider ServiceProvider {
			get => serviceProvider ?? throw new InvalidOperationException("The extension's services have not been built yet.");
		}

		IServiceProvider? serviceProvider;

		/// <summary>The version of the extension's assembly.</summary>
		protected Version ExtensionAssemblyVersion => GetType().Assembly.GetName().Version ?? new Version(0, 0);

		internal Task StartAsync(IServiceProvider provider)
		{
			serviceProvider = provider;
			OpenDevelopExtensibility extensibility = provider.GetRequiredService<OpenDevelopExtensibility>();
			return Task.Run(() => shutdown.IsCancellationRequested ? Task.CompletedTask : OnInitializedAsync(extensibility, shutdown.Token));
		}

		internal void SignalShutdown() => shutdown.Cancel();

		/// <summary>Cancels <see cref="ShutdownToken"/> if that has not happened yet, and releases the extension once; later calls do nothing.</summary>
		public void Dispose()
		{
			if (Interlocked.Exchange(ref ended, 1) != 0)
				return;
			// The source is not disposed: ShutdownToken must stay readable for work that is still winding down.
			try {
				shutdown.Cancel();
			} finally {
				Dispose(true);
				GC.SuppressFinalize(this);
			}
		}

		/// <summary>Releases the extension's resources; <paramref name="isDisposing"/> is true when called from <see cref="Dispose()"/>.</summary>
		protected virtual void Dispose(bool isDisposing)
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
		/// Which machine the extension belongs on once the workspace can be remote: <see cref="ExtensionKind.UI"/> beside
		/// the IDE's window, or <see cref="ExtensionKind.Workspace"/> beside the files, builds and tools it works on. Null
		/// (the default) means UI for an extension with <see cref="RequiresInProcessHosting"/> and Workspace otherwise.
		/// An in-process extension cannot be Workspace: the build refuses it. Today both kinds run on the one machine.
		/// </summary>
		public ExtensionKind? Kind { get; init; }

		/// <summary>The declared <see cref="Kind"/>, or the one implied by <see cref="RequiresInProcessHosting"/>.</summary>
		public ExtensionKind EffectiveKind => Kind ?? (RequiresInProcessHosting ? ExtensionKind.UI : ExtensionKind.Workspace);

		/// <summary>
		/// When the extension needs to be loaded (VS's LoadedWhen). OpenDevelop already starts an extension's add-in
		/// host only when one of its contributions is first used, so the constraint is kept as metadata; null (the
		/// default) means the same as in VS: no constraint of its own.
		/// </summary>
		public ActivationConstraint? LoadedWhen { get; init; }
	}

	/// <summary>
	/// Where an extension runs when the IDE's window and the workspace are on different machines (remote development,
	/// planned for 6.1); like VS Code's extension kind.
	/// </summary>
	public enum ExtensionKind
	{
		/// <summary>Beside the workspace: reads and changes its files, runs its builds and tools, shows UI only as Remote UI.</summary>
		Workspace = 0,
		/// <summary>Beside the IDE's window: works on the IDE itself or renders, and never touches the workspace's files directly.</summary>
		UI = 1,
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

		/// <summary>
		/// The processor architectures the extension can be installed on, as VS's <c>InstallationTargetArchitecture</c>;
		/// null (the default) means every one the IDE runs on. Compared with the architecture of the IDE's process and
		/// enforced like <see cref="InstallationTargetOperatingSystems"/>; both must hold.
		/// </summary>
		public ProcessorArchitectures? InstallationTargetArchitecture { get; init; }

		/// <summary>
		/// The OpenDevelop versions the extension can be installed on, as VS's <c>InstallationTargetVersion</c>: a lowest
		/// version such as <c>6.1</c>, or a range such as <c>[6.1,7.0)</c>, <c>[6.1,)</c> or <c>[6.1,6.4]</c> (a bracket
		/// includes the version, a parenthesis after the upper one excludes it). Null (the default) means every version with
		/// the API the extension was built against, which is checked in any case.
		/// </summary>
		public string? InstallationTargetVersion { get; init; }

		/// <summary>
		/// The extension's license, which the AddIn manager links to: an <c>http</c> or <c>https</c> address, or the relative
		/// path of a document in the package (<c>.txt</c>, <c>.md</c>, <c>.rtf</c>, <c>.html</c> or <c>.pdf</c>).
		/// </summary>
		public string? License { get; init; }

		/// <summary>The <c>http</c> or <c>https</c> address of the extension's page, which the AddIn manager links to.</summary>
		public string? MoreInfo { get; init; }

		/// <summary>What changed in this version, which the AddIn manager links to: an address or a document, as <see cref="License"/>.</summary>
		public string? ReleaseNotes { get; init; }

		/// <summary>The relative path of the icon (PNG, JPEG, GIF, BMP or ICO) the AddIn manager lists the extension with.</summary>
		public string? Icon { get; init; }

		/// <summary>The relative path of a picture (as <see cref="Icon"/>) the AddIn manager shows with the extension's details.</summary>
		public string? PreviewImage { get; init; }

		/// <summary>Words the AddIn manager shows with the extension and finds it by.</summary>
		public string[] Tags { get; init; } = Array.Empty<string>();

		/// <summary>True for a preview of the extension; the AddIn manager says so beside its name.</summary>
		public bool Preview { get; init; }
	}

	/// <summary>The processor architectures of <see cref="ExtensionMetadata.InstallationTargetArchitecture"/>.</summary>
	[Flags]
	public enum ProcessorArchitectures
	{
		None = 0,
		X64 = 1,
		Arm64 = 2,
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
