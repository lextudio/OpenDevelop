using ICSharpCode.SharpDevelop.Startup;

/// <summary>
/// Runs in the IDE's process before its Main (DOTNET_STARTUP_HOOKS), so that the IDE's files are found as usual, and never returns to it:
/// from here on this is a program that owns the application, like the head of a platform without the desktop's start.
/// </summary>
internal static class StartupHook
{
    /// <summary>What the test finds again through the services: that this head's own were there before the add-ins.</summary>
    sealed class HeadService;

    public static void Initialize()
    {
        Run();
        Environment.Exit(0);
    }

    static void Run()
    {
        bool registered = false;
        Environment.SetEnvironmentVariable("MSBuildToolsPath", null); // the IDE sets it when it has chosen its .NET SDK
        var start = HostedStartup.Create(new HostedStartupOptions
        {
            ApplicationRootPath = Environment.GetEnvironmentVariable("HEAD_ROOT")!,
            ConfigDirectory = Environment.GetEnvironmentVariable("HEAD_CONFIG")!,
            InitialFiles = [Environment.GetEnvironmentVariable("HEAD_FILE")!],
            RegisterServices = services =>
            {
                registered = true;
                services.AddService(typeof(HeadService), new HeadService());
                Console.WriteLine("head: add-ins before the services: " + ICSharpCode.SharpDevelop.SD.AddInTree.AddIns.Count);
                Console.WriteLine("head: SDK chosen before the services: " + (Environment.GetEnvironmentVariable("MSBuildToolsPath") != null));
            },
        });
        start.Application.Startup += (_, _) =>
        {
            // Each step in a turn of its own, as a platform with its own loop wants it.
            var dispatcher = start.Application.Dispatcher;
            dispatcher.BeginInvoke(() =>
            {
                start.StartCore();
                Console.WriteLine($"head: core started, services registered: {registered && ICSharpCode.SharpDevelop.SD.Services.GetService(typeof(HeadService)) is HeadService}");
                dispatcher.BeginInvoke(() =>
                {
                    start.ShowWorkbench();
                    Console.WriteLine("head: workbench shown, ends with " + start.Application.ShutdownMode);
                });
            });
        };
        start.Application.Exit += (_, _) => Console.WriteLine("head: application ended");
        start.Application.Run();
        Console.WriteLine("head: loop ended");
    }
}
