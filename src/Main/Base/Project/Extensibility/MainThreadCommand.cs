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

	/// <summary>
	/// A command with a check box for a state the IDE's own model holds, which may differ per menu's owner (one per
	/// console, say) and change without the command: its check boxes read the state instead of the last one it set.
	/// </summary>
	public abstract class MainThreadToggleCommand : ToggleCommand
	{
		/// <summary>The state now, on the main thread, for the menu or toolbar of <paramref name="owner"/>.</summary>
		public abstract bool GetIsChecked(object owner);

		protected abstract void SetIsChecked(object owner, bool value);

		public sealed override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				object owner = SDExtensibilityHost.CallerOf(context);
				SetIsChecked(owner, !GetIsChecked(owner));
				IsChecked = GetIsChecked(owner); // tells the check boxes
			});
	}
}
