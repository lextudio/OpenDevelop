using System;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Shell
{
	/// <summary>The buttons of a prompt.</summary>
	public enum PromptOptions
	{
		/// <summary>An OK button; the result is always <c>true</c>.</summary>
		OK,
		/// <summary>OK and Cancel; the result is <c>true</c> for OK.</summary>
		OKCancel,
	}

	/// <summary>The shell area: prompts and other IDE-wide UI.</summary>
	public sealed class ShellExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal ShellExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>Shows a modal prompt owned by the IDE and returns whether the user accepted it.</summary>
		public Task<bool> ShowPromptAsync(string message, PromptOptions options, CancellationToken cancellationToken)
		{
			if (message == null)
				throw new ArgumentNullException(nameof(message));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.ShowPromptAsync(message, options, cancellationToken);
		}
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Shell;

	public static class ShellExtensibilityExtensions
	{
		/// <summary>The shell area of the IDE API.</summary>
		public static ShellExtensibility Shell(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new ShellExtensibility(extensibility);
		}
	}
}
