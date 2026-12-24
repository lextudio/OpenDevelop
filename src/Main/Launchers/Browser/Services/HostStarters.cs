using System.ComponentModel;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace OpenDevelop.Launchers.Browser;

/// <summary>The hosts that a page can start. The one of the Windows Forms designer is not among them.</summary>
sealed class HostStarters(params IDesignerHostStarter[] starters) : IDesignerHostStarter
{
	public bool CanStart(string hostAssembly) => starters.Any(starter => starter.CanStart(hostAssembly));

	public Task<IDesignerHostConnection> StartAsync(DesignerHostStart start, CancellationToken cancellationToken)
	{
		IDesignerHostStarter starter = starters.FirstOrDefault(starter => starter.CanStart(start.HostAssembly))
			?? throw new Win32Exception(2, $"A web page cannot start '{Path.GetFileName(start.HostAssembly)}'.");
		return starter.StartAsync(start, cancellationToken);
	}
}
