#nullable enable
using System;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices.Xaml;
using ICSharpCode.SharpDevelop.Project;
using Nerdbank.Streams;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Languages;

namespace ICSharpCode.XamlBinding
{
	/// <summary>
	/// The language server of .xaml files, as VS has one per file type: each connection is a
	/// <see cref="XamlLanguageServerProxy"/> session that routes every document to the server of its XAML runtime and
	/// project, as registered with <see cref="XamlLanguageServers"/> by the addin that owns the runtime (the WPF designer
	/// registers Microsoft WPF's and LibreWPF's, the WinUI designer Microsoft WinUI's and Uno's, the MAUI addin MAUI's). A
	/// file whose runtime has no server gets no language service (lexical highlighting only) rather than another
	/// runtime's.
	/// </summary>
	[Contribution]
	public sealed class XamlLanguageServerProvider : LanguageServerProvider
	{
		public override LanguageServerProviderConfiguration LanguageServerProviderConfiguration => new("XAML",
			new[] { DocumentFilter.FromDocumentType(XamlBindingExtension.Xaml) }) {
			LanguageId = "xaml",
		};

		public override Task<IDuplexPipe?> CreateServerConnectionAsync(CancellationToken cancellationToken)
		{
			var (client, server) = FullDuplexStream.CreatePair();
			_ = XamlLanguageServerProxy.RunAsync(server, server, Resolve, Start, message => AddInLog.Log.Info(message), CancellationToken.None,
				UnavailableMessage, Watch);
			return Task.FromResult<IDuplexPipe?>(client.UsePipe());
		}

		/// <summary>A file can be open before its solution, its project's entry for it, or the add-in with its server.</summary>
		static IDisposable Watch(Action retry)
		{
			// Not on the UI thread: it reads project files.
			void Changed() => Task.Run(retry);
			EventHandler<ProjectItemEventArgs> added = (_, _) => Changed();
			SD.ProjectService.ProjectItemAdded += added;
			XamlLanguageServers.Registered += Changed;
			var opened = MessageBus<SolutionOpenedMessageEventArgs>.Subscribe((_, _) => Changed());
			return new Subscription(() => {
				opened.Dispose();
				XamlLanguageServers.Registered -= Changed;
				SD.ProjectService.ProjectItemAdded -= added;
			});
		}

		sealed class Subscription(Action end) : IDisposable
		{
			public void Dispose() => end();
		}

		/// <summary>The error for a file without a server. Where the platform can start no server, that is no error of the file, so it is only logged.</summary>
		static string? UnavailableMessage(string fileName)
		{
			string? message = XamlLanguageServers.UnavailableMessage(fileName);
			if (message == null || !(OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsBrowser()))
				return message;
			AddInLog.Log.Info(fileName + ": " + message);
			return null;
		}

		static XamlServerLaunch? Resolve(string fileName)
		{
			var spec = XamlLanguageServers.GetLaunchSpec(fileName);
			return spec == null ? null
				: new XamlServerLaunch(spec.Command + "\0" + string.Join("\0", spec.Arguments), spec.Command, spec.WorkingDirectory, spec.Arguments);
		}

		static XamlServerConnection Start(XamlServerLaunch launch)
		{
			if (XamlLanguageServers.StartInProcess?.Invoke(launch.Arguments) is { } stream)
				return new XamlServerConnection(stream, stream, stream);
			var startInfo = new ProcessStartInfo(launch.Command) {
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = false,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			if (!string.IsNullOrEmpty(launch.WorkingDirectory))
				startInfo.WorkingDirectory = launch.WorkingDirectory;
			foreach (string argument in launch.Arguments)
				startInfo.ArgumentList.Add(argument);
			Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start " + launch.Command);
			return new XamlServerConnection(process.StandardInput.BaseStream, process.StandardOutput.BaseStream, new ProcessStopper(process));
		}

		sealed class ProcessStopper(Process process) : IDisposable
		{
			public void Dispose()
			{
				try {
					if (!process.HasExited)
						process.Kill(entireProcessTree: true);
				} catch (Exception) {
				}
				process.Dispose();
			}
		}
	}
}
