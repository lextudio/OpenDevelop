using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	// The debugger: attaching the IDE's debugger to a process an extension started, and debug adapters.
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

		public async Task StartDebugAdapterAsync(OpenDevelop.Extensibility.Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(launch);
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			// The debugger add-in registers the starter when its service is created.
			_ = SD.Debugger;
			var starter = ICSharpCode.SharpDevelop.Debugging.DebugAdapters.Starter
				?? throw new InvalidOperationException("The IDE has no debugger for debug adapters.");
			await starter(Request(launch)).WaitAsync(cancellationToken);
		}

		public async Task<int?> RunDebugAdapterAsync(OpenDevelop.Extensibility.Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(launch);
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			_ = SD.Debugger;
			var runner = ICSharpCode.SharpDevelop.Debugging.DebugAdapters.Runner
				?? throw new InvalidOperationException("The IDE has no debugger for debug adapters.");
			return await runner(Request(launch), cancellationToken);
		}

		static ICSharpCode.SharpDevelop.Debugging.DebugAdapterRequest Request(OpenDevelop.Extensibility.Shell.DebugAdapterLaunch launch)
			=> new(launch.Name, launch.Executable, launch.Arguments, launch.Configuration) {
				Request = launch.Request,
				AdapterId = launch.AdapterId,
				WorkingDirectory = launch.WorkingDirectory,
				Environment = launch.Environment,
				BreakpointExtensions = launch.BreakpointExtensions,
			};

		public async Task StartFileAsync(string filePath, bool debug, CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			ICSharpCode.SharpDevelop.Project.FileRunners.Start(filePath, debug);
		}

		public async Task StartDotNetDebuggingAsync(OpenDevelop.Extensibility.Shell.DotNetDebugLaunch launch, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(launch);
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			_ = SD.Debugger;
			var starter = ICSharpCode.SharpDevelop.Debugging.DebugAdapters.DotNetStarter
				?? throw new InvalidOperationException("The IDE has no .NET debugger.");
			await starter(new ICSharpCode.SharpDevelop.Debugging.DotNetDebugRequest(launch.Name, launch.Executable, launch.Arguments, launch.AdapterFolder, launch.Program) {
				DotNetHost = launch.DotNetHost,
				ProgramArguments = launch.ProgramArguments,
				WorkingDirectory = launch.WorkingDirectory,
				Environment = launch.Environment,
				ProjectPath = launch.ProjectPath,
				ToolEnvironment = launch.ToolEnvironment,
			}).WaitAsync(cancellationToken);
		}

		public async Task AttachDotNetDebuggerAsync(OpenDevelop.Extensibility.Shell.DotNetDebugAttach attach, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(attach);
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			_ = SD.Debugger;
			var attacher = ICSharpCode.SharpDevelop.Debugging.DebugAdapters.DotNetAttacher
				?? throw new InvalidOperationException("The IDE has no .NET debugger.");
			await attacher(new ICSharpCode.SharpDevelop.Debugging.DotNetAttachRequest(attach.Name, attach.Executable, attach.Arguments, attach.AdapterFolder, attach.ProcessId) {
				DotNetHost = attach.DotNetHost,
				ToolEnvironment = attach.ToolEnvironment,
			}).WaitAsync(cancellationToken);
		}

		public async Task<OpenDevelop.Extensibility.Shell.DotNetDebugAdapter> PrepareDotNetDebugAdapterAsync(string architecture, CancellationToken cancellationToken)
		{
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
			_ = SD.Debugger;
			var preparer = ICSharpCode.SharpDevelop.Debugging.DebugAdapters.DotNetAdapterPreparer
				?? throw new InvalidOperationException("The IDE has no .NET debugger.");
			var (folder, version) = await preparer(architecture).WaitAsync(cancellationToken);
			return new OpenDevelop.Extensibility.Shell.DotNetDebugAdapter(folder, version);
		}
	}
}
