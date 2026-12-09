using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// A command of an in-process extension that works on the IDE's own model (editors, pads, projects), which lives on
	/// the main thread: the IDE runs an extension command in the background, and this one returns to the main thread.
	/// </summary>
	public abstract class MainThreadCommand : Command
	{
		public sealed override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => Run(context));

		/// <summary>Runs the command on the main thread.</summary>
		/// <param name="context">Where it was invoked; <see cref="SDExtensibilityHost.CallerOf"/> gives its menu's owner.</param>
		protected abstract void Run(IClientContext context);

		/// <summary>Runs the command for IDE code, which is on the main thread and has no menu's owner.</summary>
		public void Run() => Run(null);
	}
}
