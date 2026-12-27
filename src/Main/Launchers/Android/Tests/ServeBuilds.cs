// The build process of the tablet, on this computer: dotnet run ServeBuilds.cs -- <the files folder of build.sh>
#:property JsonSerializerIsReflectionEnabledByDefault=true
using System.Reflection;

var launcher = Assembly.LoadFrom(Path.Combine(args[0], "OpenDevelop.Android.Ide.dll"));
launcher.GetType("OpenDevelop.Launchers.Ide.BuildHost", throwOnError: true)!.GetMethod("Run")!.CreateDelegate<Action<string>>()(args[0]);
