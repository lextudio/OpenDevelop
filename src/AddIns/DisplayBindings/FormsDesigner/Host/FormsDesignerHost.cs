using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>The host for a platform that cannot start it as a program. Who calls this has registered the Windows Forms platform.</summary>
public static class FormsDesignerHost
{
	/// <summary>Serves the IDE at the other end of the stream until it ends.</summary>
	/// <param name="context">Runs one request after the other, on the thread of the controls.</param>
	public static Task RunAsync(Stream stream, string token, SynchronizationContext context)
		=> DesignerChildHost.RunAsync(stream, new MultiDocumentDesignerHostService(token), context);
}
