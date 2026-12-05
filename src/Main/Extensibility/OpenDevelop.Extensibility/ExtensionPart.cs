using System;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// Base class of the parts an extension contributes. The host sets <see cref="Extensibility"/> before it calls
	/// <see cref="InitializeAsync"/>.
	/// </summary>
	public abstract class ExtensionPart
	{
		OpenDevelopExtensibility? extensibility;

		/// <summary>The entry point to the IDE's API areas (<c>Shell()</c>, ...).</summary>
		public OpenDevelopExtensibility Extensibility {
			get => extensibility ?? throw new InvalidOperationException("The part has not been initialized by the host yet.");
			internal set => extensibility = value;
		}

		/// <summary>Called once, before the part is first used. Runs on a background thread.</summary>
		public virtual Task InitializeAsync(CancellationToken cancellationToken) => Task.CompletedTask;

		internal static void Attach(ExtensionPart part, OpenDevelopExtensibility extensibility) => part.Extensibility = extensibility;
	}
}
