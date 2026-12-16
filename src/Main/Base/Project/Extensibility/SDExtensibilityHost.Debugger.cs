using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	// The debugger: attaching the IDE's debugger to a process an extension started.
	public sealed partial class SDExtensibilityHost
	{
		public async Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			var debugger = SD.Debugger ?? throw new InvalidOperationException("The IDE has no debugger.");
			// AttachAsync is a public method of the debugger add-in's service, not of IDebuggerService.
			MethodInfo attach = debugger.GetType().GetMethod("AttachAsync", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(int) }, null)
				?? throw new InvalidOperationException("The IDE's debugger cannot attach to a process.");
			if (attach.Invoke(debugger, BindingFlags.DoNotWrapExceptions, null, new object[] { processId }, null) is Task task)
				await task.WaitAsync(cancellationToken);
		}
	}
}
