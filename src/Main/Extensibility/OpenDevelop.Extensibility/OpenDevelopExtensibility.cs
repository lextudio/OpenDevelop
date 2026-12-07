using System;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// The entry point to the IDE's API. Areas are reached through extension methods (<c>Shell()</c>, ...), so new
	/// areas can be added without changing this type. Every member of every area is asynchronous, takes a
	/// <see cref="System.Threading.CancellationToken"/> last, and never hands out a live IDE object.
	/// </summary>
	public sealed class OpenDevelopExtensibility
	{
		internal OpenDevelopExtensibility(IExtensibilityHost host)
		{
			Host = host ?? throw new ArgumentNullException(nameof(host));
		}

		internal IExtensibilityHost Host { get; }

		// The live tool window of each type (Shell().GetToolWindow<T>()); hosts add and release them.
		internal System.Collections.Concurrent.ConcurrentDictionary<Type, OpenDevelop.Extensibility.ToolWindows.ToolWindow> LiveToolWindows { get; } = new();
	}
}
