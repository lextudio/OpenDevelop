#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.IO;
using System.Windows;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Sda;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Updates;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Startup
{
	/// <summary>What a head tells the IDE about the place it runs in, see <see cref="HostedStartup"/>.</summary>
	public sealed class HostedStartupOptions
	{
		/// <summary>The folder with data and AddIns.</summary>
		public required string ApplicationRootPath { get; init; }

		/// <summary>The folder for the settings and the user's add-ins; it is created when it is missing.</summary>
		public required string ConfigDirectory { get; init; }

		/// <summary>Whether add-ins that the user installs are loaded, from the settings folder and where its AddIns.xml says.</summary>
		public bool AllowUserAddIns { get; init; } = true;

		/// <summary>Files, projects or solutions to open at the start.</summary>
		public IReadOnlyList<string> InitialFiles { get; init; } = Array.Empty<string>();

		/// <summary>
		/// Adds the platform's own services, such as what starts programs. Called once the settings can be read and before any
		/// add-in runs; a service that is there already is not replaced by the IDE's.
		/// </summary>
		public Action<IServiceContainer>? RegisterServices { get; init; }
	}

	/// <summary>
	/// Starts the IDE where the platform owns the application and its loop (a phone, a tablet, a web page), in place of
	/// SharpDevelopMain, which runs the loop itself. All calls are made on the UI thread. The two steps may be made in different turns
	/// of the loop, so that the platform can handle its events in between.
	/// </summary>
	/// <remarks>
	/// Module initializers of this assembly run before any of its code: a head without an entry assembly or a command line has to
	/// provide them (Assembly.SetEntryAssembly) before it touches this class.
	/// </remarks>
	public sealed class HostedStartup
	{
		readonly HostedStartupOptions options;
		SharpDevelopHost? host;
		bool workbenchShown;

		HostedStartup(HostedStartupOptions options, Application application)
		{
			this.options = options;
			Application = application;
		}

		/// <summary>The IDE's application, for the platform to run. It does not end before the workbench is shown.</summary>
		public Application Application { get; }

		/// <summary>Creates the application, without starting its loop.</summary>
		public static HostedStartup Create(HostedStartupOptions options)
		{
			ArgumentNullException.ThrowIfNull(options);
			SharpDevelopMain.PrepareHosted();
			// Before the first text is measured, as on the desktop.
			FontService.RegisterApplicationFonts(options.ApplicationRootPath);
			ShellProduct.Initialize(options.ApplicationRootPath);
			UpdateService.IsUpdatedByHost = true;
			PortableTextCompatibility.Initialize();
			return new HostedStartup(options, new App { ShutdownMode = ShutdownMode.OnExplicitShutdown });
		}

		/// <summary>Starts the services and loads the add-ins.</summary>
		public void StartCore()
		{
			if (host != null)
				throw new InvalidOperationException("The core was started already.");
			Directory.CreateDirectory(options.ConfigDirectory);
			PerfTimeline.Begin(PerfTimeline.Startup);
			host = new SharpDevelopHost(CreateSettings(options));
		}

		internal static StartupSettings CreateSettings(HostedStartupOptions options)
		{
			bool userAddIns = options.AllowUserAddIns && (ShellProduct.Current == null || ShellProduct.Current.UserExtensions);
			var settings = new StartupSettings {
				ApplicationRootPath = options.ApplicationRootPath,
				ConfigDirectory = options.ConfigDirectory,
				DomPersistencePath = ShellProduct.Current == null ? Path.Combine(options.ConfigDirectory, "dom") : null,
				AllowUserAddIns = userAddIns,
				AllowAddInConfigurationAndExternalAddIns = userAddIns,
				RegisterServices = options.RegisterServices,
			};
			if (ShellProduct.Current != null)
				settings.PropertiesName = "Properties";
			settings.AddAddInsFromDirectory(Path.Combine(options.ApplicationRootPath, "AddIns"));
			return settings;
		}

		/// <summary>Opens the main window and returns. The application then ends with that window.</summary>
		public void ShowWorkbench()
		{
			if (host == null)
				throw new InvalidOperationException("The core was not started.");
			if (workbenchShown)
				throw new InvalidOperationException("The workbench was shown already.");
			workbenchShown = true;
			WorkbenchStartup.ExternalRunLoop = true;
			var settings = new WorkbenchSettings { RunOnNewThread = false };
			foreach (string file in options.InitialFiles)
				settings.InitialFileList.Add(file);
			host.RunWorkbench(settings);
			Application.ShutdownMode = ShutdownMode.OnMainWindowClose;
		}
	}
}
