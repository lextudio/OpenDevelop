using System;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// Base class of the parts an extension contributes. The host sets <see cref="Extensibility"/> before it calls
	/// <see cref="InitializeAsync"/>.
	/// </summary>
	public abstract class ExtensionPart : IDisposable
	{
		OpenDevelopExtensibility? extensibility;

		/// <summary>The entry point to the IDE's API areas (<c>Shell()</c>, ...).</summary>
		public OpenDevelopExtensibility Extensibility {
			get => extensibility ?? throw new InvalidOperationException("The part has not been initialized by the host yet.");
			internal set => extensibility = value;
		}

		/// <summary>Called once, before the part is first used. Runs on a background thread.</summary>
		public virtual Task InitializeAsync(CancellationToken cancellationToken) => Task.CompletedTask;

		/// <summary>The entry point, or null before the host attached the part.</summary>
		internal OpenDevelopExtensibility? TryGetExtensibility() => extensibility;

		internal static void Attach(ExtensionPart part, OpenDevelopExtensibility extensibility) => part.Extensibility = extensibility;

		/// <summary>True once <see cref="Dispose()"/> ran.</summary>
		protected bool IsDisposed { get; private set; }

		/// <summary>
		/// Releases the part, as VS's ExtensionPart.Dispose: the host calls it when it is done with the part (a tool window
		/// when it closes, every other part when the extension's process is shut down). Runs
		/// <see cref="Dispose(bool)"/> once; later calls do nothing. An override must call the base method.
		/// </summary>
		public virtual void Dispose()
		{
			if (IsDisposed)
				return;
			IsDisposed = true;
			Dispose(true);
			GC.SuppressFinalize(this);
		}

		/// <summary>Releases the part's resources; <paramref name="isDisposing"/> is true when called from <see cref="Dispose()"/>.</summary>
		protected virtual void Dispose(bool isDisposing)
		{
		}
	}
}
