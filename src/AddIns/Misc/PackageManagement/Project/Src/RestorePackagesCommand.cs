// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Linq;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project.Sdk;
using OpenDevelop.Extensibility;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// Restores the packages of the open solution with the .NET SDK chosen in Tools &gt; Options, and only in a trusted workspace,
	/// because a restore runs the projects' MSBuild code.
	/// </summary>
	public class RestorePackagesCommand
	{
		IPackageManagementOutputMessagesView outputMessagesView;
		IPackageManagementSolution solution;
		readonly Func<DotNetSdkService.SdkChoice> resolveSdk;
		readonly IProgramProcessStarter starter;
		
		public RestorePackagesCommand()
			: this(PackageManagementServices.OutputMessagesView, PackageManagementServices.Solution,
				() => DotNetSdkService.ResolveSdkForSolution(SD.ProjectService.CurrentSolution), null)
		{
		}
		
		/// <param name="resolveSdk">The SDK that restores, or null when none is usable.</param>
		/// <param name="starter">Starts <c>dotnet</c> instead of the IDE's starter; null for that one.</param>
		public RestorePackagesCommand(
			IPackageManagementOutputMessagesView outputMessagesView,
			IPackageManagementSolution solution,
			Func<DotNetSdkService.SdkChoice> resolveSdk,
			IProgramProcessStarter starter)
		{
			this.outputMessagesView = outputMessagesView;
			this.solution = solution;
			this.resolveSdk = resolveSdk;
			this.starter = starter;
		}
		
		public void Run()
		{
			_ = RunAsync();
		}

		/// <summary>Completes when the restore has ended. Every problem goes to the output window.</summary>
		public async Task RunAsync()
		{
			try {
				ClearOutputWindow();
				BringOutputWindowToFront();
				await RunRestoreAsync();
			} catch (Exception ex) {
				AddInLog.Log.Debug(ex.ToString());
				outputMessagesView.AppendLine(ex.Message);
			}
		}
		
		void ClearOutputWindow()
		{
			outputMessagesView.Clear();
		}
		
		void BringOutputWindowToFront()
		{
			// Looked up via the already-established SD.OutputPad service, not
			// CompilerMessageView.Instance: CompilerMessageView's real implementation now lives in
			// the App project (doc/technotes/ilspy.md "Docking and layout replacement"), which this
			// AddIn - like most - only references the Base project, not the App project.
			SD.OutputPad.BringToFront();
		}
		
		async Task RunRestoreAsync()
		{
			if (!WorkspaceTrust.Demand(TrustCapability.ExecuteBuild)) {
				outputMessagesView.AppendLine(WorkspaceTrust.DescribeDenial(TrustCapability.ExecuteBuild));
				return;
			}
			DotNetSdkService.SdkChoice choice = resolveSdk();
			if (choice?.Sdk == null || string.IsNullOrEmpty(choice.Version)) {
				outputMessagesView.AppendLine(RestoreStartInfo.NoSdk);
				return;
			}
			System.Diagnostics.ProcessStartInfo startInfo;
			try {
				startInfo = RestoreStartInfo.Create(choice, solution.FileName);
			} catch (System.InvalidOperationException ex) {
				outputMessagesView.AppendLine(ex.Message);
				return;
			}

			var runner = new ProcessRunner(starter);
			runner.WorkingDirectory = startInfo.WorkingDirectory;
			runner.EnvironmentVariables.Clear();
			foreach (var variable in startInfo.Environment)
				runner.EnvironmentVariables[variable.Key] = variable.Value;
			await runner.RunInOutputPadAsync(outputMessagesView.OutputCategory, startInfo.FileName, startInfo.ArgumentList.ToArray());
		}
	}
}
