using System.Text.Json;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml.Linq;

using Xunit;

namespace OpenDevelop.IntegrationTests;

[Collection("50 Debugger fixture")]
public sealed class DebuggerIntegrationTests
{
    readonly OpenDevelopAppFixture _app;

    public DebuggerIntegrationTests(OpenDevelopAppFixture app)
    {
        _app = app;
    }

    [Fact]
    public async Task ClassLibrary_DebugOptionsLaunchExternalHostAndHitLibraryBreakpoint()
    {
        var directory = Path.Combine(Path.GetTempPath(), "opendevelop-library-debug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var projectPath = Path.Combine(directory, "LibraryUnderTest.csproj");
        var librarySource = Path.Combine(directory, "LibraryCode.cs");
        var hostDirectory = Path.Combine(directory, "HostApp");
        Directory.CreateDirectory(hostDirectory);
        var hostProjectPath = Path.Combine(hostDirectory, "HostApp.csproj");
        File.WriteAllText(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Library</OutputType><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup><ItemGroup><Compile Include=\"LibraryCode.cs\" /></ItemGroup></Project>");
        File.WriteAllText(librarySource, "public static class LibraryCode\n{\n    public static string Run()\n    {\n        var result = \"library hit\";\n        return result;\n    }\n}\n");
        File.WriteAllText(hostProjectPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup><ItemGroup><Compile Include=\"Program.cs\" /><ProjectReference Include=\"../LibraryUnderTest.csproj\" /></ItemGroup></Project>");
        File.WriteAllText(Path.Combine(hostDirectory, "Program.cs"), "System.Console.WriteLine(LibraryCode.Run());");
        try
        {
            using (var build = Process.Start(new ProcessStartInfo("dotnet") {
                ArgumentList = { "build", hostProjectPath, "-c", "Debug", "--nologo" },
                WorkingDirectory = directory,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!)
            {
                var output = await build.StandardOutput.ReadToEndAsync();
                var error = await build.StandardError.ReadToEndAsync();
                await build.WaitForExitAsync();
                Assert.True(build.ExitCode == 0, output + error);
            }
            var hostOutput = Path.Combine(hostDirectory, "bin", "Debug", "net10.0");
            var hostDll = Path.Combine(hostOutput, "HostApp.dll");
            Assert.True(File.Exists(hostDll));

            var opened = await _app.ReopenSolutionAsync(projectPath);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            var selected = await _app.InvokeAsync("od.project-browser.select", "Project", "LibraryUnderTest");
            Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());

            var result = await _app.InvokeAsync("od.project-browser.open-selected");
            Assert.True(result.GetProperty("projectOptionsOpen").GetBoolean(), result.ToString());
            Assert.Equal("LibraryUnderTest", result.GetProperty("projectName").GetString());
            Assert.Contains(result.GetProperty("tabs").EnumerateArray(), tab =>
                tab.GetString()?.Contains("Debug", StringComparison.OrdinalIgnoreCase) == true);

            var configured = await _app.InvokeAsync("od.project-options.configure-debug-host", hostDll, hostOutput);
            Assert.True(configured.GetProperty("success").GetBoolean(), configured.ToString());
            Assert.True(configured.GetProperty("libraryHintVisible").GetBoolean(), configured.ToString());
            Assert.True(configured.GetProperty("startable").GetBoolean(), configured.ToString());
            Assert.Equal("Program", configured.GetProperty("startAction").GetString());
            var projectXml = XDocument.Load(projectPath);
            Assert.Equal("Program", projectXml.Descendants("StartAction").Single().Value);
            Assert.Equal(hostDll, projectXml.Descendants("StartProgram").Single().Value);

            var breakpointLine = FindLine(librarySource, "var result = \"library hit\";");
            await _app.InvokeAsync("od.open-file", librarySource);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            var breakpoint = await _app.InvokeAsync("od.debug.set-breakpoint", librarySource, breakpointLine);
            Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());
            var shortcut = await _app.InvokeAsync("od.workbench.invoke-shortcut", "f5");
            Assert.True(shortcut.GetProperty("success").GetBoolean(), shortcut.ToString());
            JsonElement debug = default;
            var deadline = DateTime.UtcNow.AddSeconds(45);
            while (DateTime.UtcNow < deadline)
            {
                debug = await _app.InvokeAsync("od.debug.location");
                if (debug.GetProperty("stopped").GetBoolean()) break;
                await Task.Delay(200);
            }
            if (!debug.GetProperty("stopped").GetBoolean())
            {
                var output = await _app.InvokeAsync("od.debug.output");
                Assert.Fail($"The library breakpoint was not hit. Start: {debug}; Debug output: {output}");
            }
            Assert.Equal(breakpointLine, debug.GetProperty("currentLine").GetInt32());
            Assert.EndsWith("LibraryCode.cs", Normalize(debug.GetProperty("currentFile").GetString()));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            Directory.Delete(directory, recursive: true);
        }
    }

    // A managed app pinned by PlatformTarget runs, and so must be debugged, as that architecture
    // regardless of the IDE's own: the adapter and the `dotnet` host follow the debuggee.
    [Theory]
    [InlineData("x86")]
    [InlineData("x64")]
    [InlineData("arm64")]
    public async Task ConsoleApp_WithPlatformTarget_HitsBreakpointRegardlessOfIdeArchitecture(string platformTarget)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Per-architecture dotnet hosts are located the Windows way");
        var architecture = ArchitectureFor(platformTarget);
        Assert.SkipWhen(architecture == Architecture.Arm64 && RuntimeInformation.OSArchitecture != Architecture.Arm64,
            "An ARM64 program cannot run on this machine");
        SkipOrFailWithoutRuntime(architecture, FindDotNetRoot(architecture));
        var directory = Path.Combine(Path.GetTempPath(), "opendevelop-platform-debug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var projectPath = Path.Combine(directory, "PlatformApp.csproj");
        var source = Path.Combine(directory, "Program.cs");
        File.WriteAllText(projectPath, $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><PlatformTarget>{platformTarget}</PlatformTarget><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup><ItemGroup><Compile Include=\"Program.cs\" /></ItemGroup></Project>");
        File.WriteAllText(source, "var bitness = System.IntPtr.Size * 8;\nSystem.Console.WriteLine(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture + \" \" + bitness);\n");
        try
        {
            await RunToolAsync("dotnet", directory, "build", projectPath, "-c", "Debug", "--nologo");

            var opened = await _app.ReopenSolutionAsync(projectPath);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            var breakpointLine = FindLine(source, "System.Console.WriteLine");
            await _app.InvokeAsync("od.open-file", source);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            var breakpoint = await _app.InvokeAsync("od.debug.set-breakpoint", source, breakpointLine);
            Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());
            var shortcut = await _app.InvokeAsync("od.workbench.invoke-shortcut", "f5");
            Assert.True(shortcut.GetProperty("success").GetBoolean(), shortcut.ToString());

            JsonElement debug = default;
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                debug = await _app.InvokeAsync("od.debug.location");
                if (debug.GetProperty("stopped").GetBoolean()) break;
                await Task.Delay(200);
            }
            var output = await _app.InvokeAsync("od.debug.output");
            Assert.True(debug.GetProperty("stopped").GetBoolean(), $"The breakpoint was not hit. Location: {debug}; Debug output: {output}");
            Assert.Equal(breakpointLine, debug.GetProperty("currentLine").GetInt32());
            Assert.EndsWith("Program.cs", Normalize(debug.GetProperty("currentFile").GetString()));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // The adapter must be of the process's architecture, not the IDE's: on Windows ARM64 most programs still run as x64
    [Theory]
    [InlineData("x86")]
    [InlineData("x64")]
    [InlineData("arm64")]
    public async Task Attach_ToAProgramOfAnyArchitecture_HitsABreakpoint(string programArchitecture)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), "Only Windows and macOS run programs of another architecture");
        var architecture = ArchitectureFor(programArchitecture);
        Assert.SkipWhen(architecture == Architecture.Arm64 && RuntimeInformation.OSArchitecture != Architecture.Arm64, "An ARM64 program cannot run on this machine");
        if (OperatingSystem.IsMacOS())
        {
            Assert.SkipWhen(architecture == Architecture.X86, "macOS has no 32-bit processes");
            Assert.SkipWhen(architecture == Architecture.X64 && RuntimeInformation.OSArchitecture == Architecture.Arm64 && !RosettaInstalled(), "An x64 program needs Rosetta 2 on Apple Silicon");
        }
        var dotnetRoot = FindDotNetRoot(architecture);
        SkipOrFailWithoutRuntime(architecture, dotnetRoot);
        var fixture = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture"));
        var source = Path.Combine(fixture, "Program.cs");
        var line = FindLine(source, "var attachMarker = 7;");
        using var program = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(dotnetRoot!, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"))
        {
            UseShellExecute = false, CreateNoWindow = true, ArgumentList = { Path.Combine(fixture, "bin", "Debug", "net10.0", "AttachFixture.dll") }
        })!;
        try
        {
            Assert.False(program.WaitForExit(2000), "AttachFixture ended at once");
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await _app.InvokeAsync("od.open-file", source);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            await _app.InvokeAsync("od.debug.set-breakpoint", source, line);
            var attach = await _app.InvokeAsync("od.debug.attach", program.Id);
            Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());
            JsonElement location = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (location = await _app.InvokeAsync("od.debug.location")).GetProperty("stopped").GetBoolean(), TimeSpan.FromSeconds(30)),
                "The breakpoint was not hit: " + location + "\n" + await _app.InvokeAsync("od.debug.output"));
            Assert.Equal(line, location.GetProperty("currentLine").GetInt32());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            await _app.InvokeAsync("od.debug.stop");
            if (!program.HasExited)
                program.Kill();
        }
    }

    // Issue #14: a class library whose start program is a native host (EXCEL.EXE loading an
    // Excel-DNA add-in) was launched as `dotnet EXCEL.EXE`. NativeHost.exe stands in for Excel: it
    // starts with no CLR, then loads the library late through hostfxr.
    //
    // macOS runs the same journey with a Mach-O host (dlopen'ing libhostfxr.dylib). There is no
    // 32-bit macOS; an x64 host runs under Rosetta 2 on Apple Silicon, with DapSession running the
    // adapter under the x64 dotnet in /usr/local/share/dotnet/x64 (dbgshim cannot cross either).
    //
    // Host architecture is a theory because it is the one dimension a user cannot choose:
    // Excel-DNA add-ins ship for whichever bitness their Excel is, and a 32-bit Excel is still
    // common. dbgshim cannot cross architectures, so DapSession runs the adapter under a dotnet
    // host matching the native program; each case only needs that architecture's runtime installed.
    [Theory]
    [InlineData("x86")]
    [InlineData("x64")]
    [InlineData("arm64")]
    public async Task ClassLibrary_NativeStartProgramLoadingRuntimeLate_HitsLibraryBreakpoint(string hostArchitecture)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS(), "The native host fixture exists for Windows and macOS");
        var architecture = ArchitectureFor(hostArchitecture);
        Assert.SkipWhen(architecture == Architecture.Arm64 && RuntimeInformation.OSArchitecture != Architecture.Arm64,
            "An ARM64 native host cannot run on this machine");
        if (OperatingSystem.IsMacOS())
        {
            Assert.SkipWhen(architecture == Architecture.X86, "macOS has no 32-bit processes");
            Assert.SkipWhen(architecture == Architecture.X64 && RuntimeInformation.OSArchitecture == Architecture.Arm64 && !RosettaInstalled(),
                "An x64 native host needs Rosetta 2 on Apple Silicon");
        }
        var dotnetRoot = FindDotNetRoot(architecture);
        SkipOrFailWithoutRuntime(architecture, dotnetRoot);
        var directory = Path.Combine(Path.GetTempPath(), "opendevelop-native-host-debug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        // The host resolves "NativeHostedLibrary.AddIn, NativeHostedLibrary" -> Run(int).
        // The library itself stays AnyCPU: it is loaded into the host, so one build serves all
        // three architectures and only the native host needs a per-architecture compile.
        var projectPath = Path.Combine(directory, "NativeHostedLibrary.csproj");
        var librarySource = Path.Combine(directory, "AddIn.cs");
        File.WriteAllText(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Library</OutputType><EnableDynamicLoading>true</EnableDynamicLoading><GenerateRuntimeConfigurationFiles>true</GenerateRuntimeConfigurationFiles><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup><ItemGroup><Compile Include=\"AddIn.cs\" /></ItemGroup></Project>");
        File.WriteAllText(librarySource, "namespace NativeHostedLibrary;\n\npublic static class AddIn\n{\n    [System.Runtime.InteropServices.UnmanagedCallersOnly]\n    public static int Run(int input)\n    {\n        var doubled = input * 2;\n        return doubled + 1;\n    }\n}\n");
        try
        {
            await RunToolAsync("dotnet", directory, "build", projectPath, "-c", "Debug", "--nologo");
            var libraryOutput = Path.Combine(directory, "bin", "Debug", "net10.0");
            var libraryDll = Path.Combine(libraryOutput, "NativeHostedLibrary.dll");
            var hostExe = await BuildNativeHostAsync(directory, architecture);
            var hostArguments = $"\"{FindHostFxr(dotnetRoot!, architecture)}\" \"{Path.ChangeExtension(libraryDll, ".runtimeconfig.json")}\" \"{libraryDll}\"";

            var opened = await _app.ReopenSolutionAsync(projectPath);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            var selected = await _app.InvokeAsync("od.project-browser.select", "Project", "NativeHostedLibrary");
            Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());
            var result = await _app.InvokeAsync("od.project-browser.open-selected");
            Assert.True(result.GetProperty("projectOptionsOpen").GetBoolean(), result.ToString());
            var configured = await _app.InvokeAsync("od.project-options.configure-debug-host", hostExe, libraryOutput, hostArguments);
            Assert.True(configured.GetProperty("success").GetBoolean(), configured.ToString());
            Assert.True(configured.GetProperty("startable").GetBoolean(), configured.ToString());

            var breakpointLine = FindLine(librarySource, "return doubled + 1;");
            await _app.InvokeAsync("od.open-file", librarySource);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            var breakpoint = await _app.InvokeAsync("od.debug.set-breakpoint", librarySource, breakpointLine);
            Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());
            var shortcut = await _app.InvokeAsync("od.workbench.invoke-shortcut", "f5");
            Assert.True(shortcut.GetProperty("success").GetBoolean(), shortcut.ToString());

            JsonElement debug = default;
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                debug = await _app.InvokeAsync("od.debug.location");
                if (debug.GetProperty("stopped").GetBoolean()) break;
                await Task.Delay(200);
            }
            var output = await _app.InvokeAsync("od.debug.output");
            Assert.True(debug.GetProperty("stopped").GetBoolean(), $"The library breakpoint was not hit. Location: {debug}; Debug output: {output}");
            Assert.Equal(breakpointLine, debug.GetProperty("currentLine").GetInt32());
            Assert.EndsWith("AddIn.cs", Normalize(debug.GetProperty("currentFile").GetString()));
            var outputText = output.GetProperty("text").GetString() ?? string.Empty;
            Assert.Contains("native program", outputText);
            Assert.DoesNotContain("ERROR", outputText);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // Stands in for EXCEL.EXE: no CLR at startup, .NET arrives later through hostfxr. Written
    // out here rather than read from a submodule's test tree, so this regression test does not
    // depend on another repository's source layout.
    const string NativeHostSource = """
        // Minimal native host that loads a .NET class library late through hostfxr, mirroring how
        // Excel-DNA loads a .NET add-in into EXCEL.EXE. No CLR is present when the process starts.
        // Usage: NativeHost.exe <hostfxr.dll> <library.runtimeconfig.json> <library.dll>
        #include <windows.h>
        #include <stdio.h>

        typedef void* hostfxr_handle;
        typedef int (__cdecl *hostfxr_initialize_for_runtime_config_fn)(const wchar_t* runtime_config_path, const void* parameters, hostfxr_handle* host_context_handle);
        typedef int (__cdecl *hostfxr_get_runtime_delegate_fn)(const hostfxr_handle host_context_handle, int type, void** delegate);
        typedef int (__cdecl *hostfxr_close_fn)(const hostfxr_handle host_context_handle);
        typedef int (__stdcall *load_assembly_and_get_function_pointer_fn)(const wchar_t* assembly_path, const wchar_t* type_name, const wchar_t* method_name, const wchar_t* delegate_type_name, void* reserved, void** delegate);
        typedef int (__stdcall *run_fn)(int input);

        #define HDT_LOAD_ASSEMBLY_AND_GET_FUNCTION_POINTER 5
        #define UNMANAGEDCALLERSONLY_METHOD ((const wchar_t*)-1)

        int wmain(int argc, wchar_t** argv)
        {
            if (argc < 4)
            {
                fwprintf(stderr, L"usage: NativeHost.exe <hostfxr.dll> <runtimeconfig.json> <library.dll>\n");
                return 2;
            }

            // Native-only startup phase, like Excel initialising before it loads any .xll
            wprintf(L"NativeHost: native startup\n");
            fflush(stdout);
            Sleep(500);

            HMODULE hostfxr = LoadLibraryW(argv[1]);
            if (!hostfxr)
            {
                fwprintf(stderr, L"NativeHost: failed to load %s (%lu)\n", argv[1], GetLastError());
                return 3;
            }
            hostfxr_initialize_for_runtime_config_fn init = (hostfxr_initialize_for_runtime_config_fn)GetProcAddress(hostfxr, "hostfxr_initialize_for_runtime_config");
            hostfxr_get_runtime_delegate_fn get_delegate = (hostfxr_get_runtime_delegate_fn)GetProcAddress(hostfxr, "hostfxr_get_runtime_delegate");
            hostfxr_close_fn close = (hostfxr_close_fn)GetProcAddress(hostfxr, "hostfxr_close");
            if (!init || !get_delegate || !close)
            {
                fwprintf(stderr, L"NativeHost: hostfxr exports not found\n");
                return 4;
            }

            hostfxr_handle context = NULL;
            int rc = init(argv[2], NULL, &context);
            if (rc < 0 || !context)
            {
                fwprintf(stderr, L"NativeHost: hostfxr_initialize_for_runtime_config failed 0x%08x\n", rc);
                return 5;
            }

            load_assembly_and_get_function_pointer_fn load = NULL;
            rc = get_delegate(context, HDT_LOAD_ASSEMBLY_AND_GET_FUNCTION_POINTER, (void**)&load);
            close(context);
            if (rc < 0 || !load)
            {
                fwprintf(stderr, L"NativeHost: hostfxr_get_runtime_delegate failed 0x%08x\n", rc);
                return 6;
            }

            run_fn run = NULL;
            rc = load(argv[3], L"NativeHostedLibrary.AddIn, NativeHostedLibrary", L"Run", UNMANAGEDCALLERSONLY_METHOD, NULL, (void**)&run);
            if (rc < 0 || !run)
            {
                fwprintf(stderr, L"NativeHost: load_assembly_and_get_function_pointer failed 0x%08x\n", rc);
                return 7;
            }

            int result = run(20);
            wprintf(L"NativeHost: result %d\n", result);
            return result == 41 ? 0 : 8;
        }
        """;

    static Architecture ArchitectureFor(string name) => name switch
    {
        "x86" => Architecture.X86,
        "x64" => Architecture.X64,
        "arm64" => Architecture.Arm64,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown native host architecture")
    };

    // The vcvarsall target triple for an architecture.
    static string NativeHostTargetTriple(Architecture architecture) => architecture switch
    {
        Architecture.X86 => "x86",
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        _ => throw new ArgumentOutOfRangeException(nameof(architecture), architecture, "No vcvarsall target for this architecture")
    };

    // The VS component that installs the compiler for an architecture. Each one is a separate
    // install, so the requirement has to follow the target: asking for the x64 tools on an
    // ARM64-only install reports "no C++ tools were found" when the real problem is "the wrong
    // C++ tools". Note x64 and x86 share one component, which is why its id says x86.x64.
    static string NativeHostToolsComponent(Architecture architecture) => architecture switch
    {
        Architecture.X86 or Architecture.X64 => "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
        Architecture.Arm64 => "Microsoft.VisualStudio.Component.VC.Tools.ARM64",
        _ => throw new ArgumentOutOfRangeException(nameof(architecture), architecture, "No Visual Studio C++ component for this architecture")
    };

    // The macOS counterpart of NativeHostSource: dlopen/dlsym instead of LoadLibraryW/GetProcAddress,
    // and char rather than wchar_t paths, which is what hostfxr takes outside Windows.
    const string MacNativeHostSource = """
        // Minimal native host that loads a .NET class library late through hostfxr.
        // Usage: NativeHost <libhostfxr.dylib> <library.runtimeconfig.json> <library.dll>
        #include <dlfcn.h>
        #include <stdio.h>
        #include <unistd.h>

        typedef void* hostfxr_handle;
        typedef int (*hostfxr_initialize_for_runtime_config_fn)(const char* runtime_config_path, const void* parameters, hostfxr_handle* host_context_handle);
        typedef int (*hostfxr_get_runtime_delegate_fn)(const hostfxr_handle host_context_handle, int type, void** delegate);
        typedef int (*hostfxr_close_fn)(const hostfxr_handle host_context_handle);
        typedef int (*load_assembly_and_get_function_pointer_fn)(const char* assembly_path, const char* type_name, const char* method_name, const char* delegate_type_name, void* reserved, void** delegate);
        typedef int (*run_fn)(int input);

        #define HDT_LOAD_ASSEMBLY_AND_GET_FUNCTION_POINTER 5
        #define UNMANAGEDCALLERSONLY_METHOD ((const char*)-1)

        int main(int argc, char** argv)
        {
            if (argc < 4)
            {
                fprintf(stderr, "usage: NativeHost <libhostfxr.dylib> <runtimeconfig.json> <library.dll>\n");
                return 2;
            }

            // Native-only startup phase, like Excel initialising before it loads any add-in
            printf("NativeHost: native startup\n");
            fflush(stdout);
            usleep(500 * 1000);

            void* hostfxr = dlopen(argv[1], RTLD_NOW | RTLD_LOCAL);
            if (!hostfxr)
            {
                fprintf(stderr, "NativeHost: failed to load %s (%s)\n", argv[1], dlerror());
                return 3;
            }
            hostfxr_initialize_for_runtime_config_fn init = (hostfxr_initialize_for_runtime_config_fn)dlsym(hostfxr, "hostfxr_initialize_for_runtime_config");
            hostfxr_get_runtime_delegate_fn get_delegate = (hostfxr_get_runtime_delegate_fn)dlsym(hostfxr, "hostfxr_get_runtime_delegate");
            hostfxr_close_fn close_context = (hostfxr_close_fn)dlsym(hostfxr, "hostfxr_close");
            if (!init || !get_delegate || !close_context)
            {
                fprintf(stderr, "NativeHost: hostfxr exports not found\n");
                return 4;
            }

            hostfxr_handle context = NULL;
            int rc = init(argv[2], NULL, &context);
            if (rc < 0 || !context)
            {
                fprintf(stderr, "NativeHost: hostfxr_initialize_for_runtime_config failed 0x%08x\n", rc);
                return 5;
            }

            load_assembly_and_get_function_pointer_fn load = NULL;
            rc = get_delegate(context, HDT_LOAD_ASSEMBLY_AND_GET_FUNCTION_POINTER, (void**)&load);
            close_context(context);
            if (rc < 0 || !load)
            {
                fprintf(stderr, "NativeHost: hostfxr_get_runtime_delegate failed 0x%08x\n", rc);
                return 6;
            }

            run_fn run = NULL;
            rc = load(argv[3], "NativeHostedLibrary.AddIn, NativeHostedLibrary", "Run", UNMANAGEDCALLERSONLY_METHOD, NULL, (void**)&run);
            if (rc < 0 || !run)
            {
                fprintf(stderr, "NativeHost: load_assembly_and_get_function_pointer failed 0x%08x\n", rc);
                return 7;
            }

            int result = run(20);
            printf("NativeHost: result %d\n", result);
            return result == 41 ? 0 : 8;
        }
        """;

    // xcrun picks the active Xcode's SDK. A bare cc can link against a Command Line Tools SDK
    // newer than its own linker ("tapi error: unknown architecture arm64e.x1-macos", measured).
    static async Task<string> BuildMacNativeHostAsync(string outputDirectory, Architecture architecture)
    {
        var source = Path.Combine(outputDirectory, "native_host.c");
        File.WriteAllText(source, MacNativeHostSource);
        var arch = architecture == Architecture.Arm64 ? "arm64" : "x86_64";
        var exe = Path.Combine(outputDirectory, "NativeHost-" + arch);
        await RunToolAsync("xcrun", outputDirectory, "--sdk", "macosx", "clang", "-g", "-arch", arch, "-o", exe, source);
        Assert.True(File.Exists(exe), $"{Path.GetFileName(exe)} was not produced");
        return exe;
    }

    static async Task<string> BuildNativeHostAsync(string outputDirectory, Architecture architecture)
    {
        if (OperatingSystem.IsMacOS())
            return await BuildMacNativeHostAsync(outputDirectory, architecture);
        var source = Path.Combine(outputDirectory, "native_host.c");
        File.WriteAllText(source, NativeHostSource);
        var vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
        Assert.True(File.Exists(vswhere), "Visual Studio with the C++ workload is required to build the native host fixture");
        var component = NativeHostToolsComponent(architecture);
        var vs = (await RunToolAsync(vswhere, outputDirectory, "-latest", "-products", "*", "-requires", component, "-property", "installationPath")).Trim();
        Assert.False(string.IsNullOrEmpty(vs), $"No Visual Studio installation providing '{component}' was found");
        var vcvars = Path.Combine(vs.Split('\n')[0].Trim(), "VC", "Auxiliary", "Build", "vcvarsall.bat");
        // Must match the dotnet host the adapter runs under - dbgshim cannot cross architectures
        var triple = NativeHostTargetTriple(architecture);
        var exe = Path.Combine(outputDirectory, $"NativeHost-{triple}.exe");
        await RunToolAsync("cmd.exe", outputDirectory, "/s", "/c", $"\"call \"{vcvars}\" {triple} >nul && cl /nologo /Zi /Fe:\"{exe}\" \"{source}\"\"");
        Assert.True(File.Exists(exe), $"{Path.GetFileName(exe)} was not produced");
        return exe;
    }

    // The standard install locations per architecture: an ARM64 machine keeps its emulated x64
    // runtime under Program Files\dotnet\x64, and 32-bit always lives under Program Files (x86).
    // Deliberately not the registry DapSession also consults, so a runtime installed elsewhere
    // skips here while the product still finds it - SkipMessageForMissingRuntime names the folders.
    static string[] DotNetRootCandidates(Architecture architecture)
    {
        if (OperatingSystem.IsMacOS())
            return MacDotNetRootCandidates();
        var programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        return architecture == Architecture.X86
            ? new[] { Path.Combine(programFilesX86, "dotnet") }
            : new[] { Path.Combine(programFiles, "dotnet", architecture == Architecture.X64 ? "x64" : "arm64"), Path.Combine(programFiles, "dotnet") };
    }

    // DOTNET_ROOT, then the installer's default location, then Homebrew's. An x64 runtime on
    // Apple Silicon lives in its own x64 subfolder; this test only uses the native one.
    static string[] MacDotNetRootCandidates() => new[] {
            Environment.GetEnvironmentVariable("DOTNET_ROOT_X64"),
            Environment.GetEnvironmentVariable("DOTNET_ROOT_ARM64"),
            Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            "/usr/local/share/dotnet/x64",
            "/usr/local/share/dotnet",
            "/opt/homebrew/opt/dotnet/libexec",
        }.Where(root => !string.IsNullOrEmpty(root)).Cast<string>().Distinct(StringComparer.Ordinal).ToArray();

    // Rosetta 2 is installed when its runtime is present; without it an x86_64 binary cannot start.
    static bool RosettaInstalled() => File.Exists("/Library/Apple/usr/libexec/oah/libRosettaRuntime");

    static string? FindDotNetRoot(Architecture architecture)
    {
        if (OperatingSystem.IsMacOS())
            return MacDotNetRootCandidates().FirstOrDefault(root => MacHostFxrPaths(root).Any(path => IsMachOFor(path, architecture)));
        var machine = MachineFor(architecture);
        return DotNetRootCandidates(architecture).FirstOrDefault(root => IsPeFor(Path.Combine(root, "dotnet.exe"), machine));
    }

    // A developer's machine may lack an architecture's runtime. The CI workflow installs them all on Windows, so there a
    // missing one is a broken setup, which a skip would hide.
    static void SkipOrFailWithoutRuntime(Architecture architecture, string? dotnetRoot)
    {
        if (dotnetRoot != null)
            return;
        Assert.False(OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", SkipMessageForMissingRuntime(architecture));
        Assert.Skip(SkipMessageForMissingRuntime(architecture));
    }

    static string SkipMessageForMissingRuntime(Architecture architecture) => OperatingSystem.IsMacOS()
        ? $"No {architecture} .NET runtime in {string.Join(", ", DotNetRootCandidates(architecture))}. On Apple Silicon an x64 one can be installed without sudo: " +
          "dotnet-install.sh --runtime dotnet --channel 10.0 --architecture x64 --install-dir ~/.dotnet-x64, then set DOTNET_ROOT_X64=~/.dotnet-x64 (the IDE reads it too)"
        : $"No {architecture} dotnet.exe in the standard locations ({string.Join(", ", DotNetRootCandidates(architecture))}); a runtime installed elsewhere is not looked for";

    static System.Reflection.PortableExecutable.Machine MachineFor(Architecture architecture) => architecture switch
    {
        Architecture.X86 => System.Reflection.PortableExecutable.Machine.I386,
        Architecture.X64 => System.Reflection.PortableExecutable.Machine.Amd64,
        Architecture.Arm64 => System.Reflection.PortableExecutable.Machine.Arm64,
        _ => throw new ArgumentOutOfRangeException(nameof(architecture), architecture, "Unknown native host architecture")
    };

    static IEnumerable<string> MacHostFxrPaths(string dotnetRoot)
    {
        var fxrRoot = Path.Combine(dotnetRoot, "host", "fxr");
        if (!Directory.Exists(fxrRoot)) return Array.Empty<string>();
        return Directory.GetDirectories(fxrRoot)
            .Where(dir => Version.TryParse(Path.GetFileName(dir).Split('-')[0], out _))
            .OrderByDescending(dir => Version.Parse(Path.GetFileName(dir).Split('-')[0]))
            .Select(dir => Path.Combine(dir, "libhostfxr.dylib"))
            .Where(File.Exists);
    }

    // Thin Mach-O only (a hostfxr is never fat): 64-bit magic, then the CPU type.
    static bool IsMachOFor(string path, Architecture architecture)
    {
        const uint MachO64Magic = 0xFEEDFACF, CpuTypeArm64 = 0x0100000C, CpuTypeX64 = 0x01000007;
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            if (reader.ReadUInt32() != MachO64Magic) return false;
            var cpu = reader.ReadUInt32();
            return architecture == Architecture.Arm64 ? cpu == CpuTypeArm64 : architecture == Architecture.X64 && cpu == CpuTypeX64;
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException)
        {
            return false;
        }
    }

    static string FindHostFxr(string dotnetRoot, Architecture architecture)
    {
        if (OperatingSystem.IsMacOS())
        {
            var dylib = MacHostFxrPaths(dotnetRoot).FirstOrDefault(path => IsMachOFor(path, architecture));
            Assert.True(dylib != null, $"No {architecture} libhostfxr.dylib exists under {dotnetRoot}");
            return dylib!;
        }
        // The debuggee LoadLibraryW's this, so it must match the debuggee's bitness; picking the
        // wrong one fails at LoadLibrary with ERROR_BAD_EXE_FORMAT (193), which names no cause.
        var fxrRoot = Path.Combine(dotnetRoot, "host", "fxr");
        Assert.True(Directory.Exists(fxrRoot), "No host/fxr directory exists under " + dotnetRoot);
        var candidates = Directory.GetDirectories(fxrRoot)
            .Where(dir => Version.TryParse(Path.GetFileName(dir).Split('-')[0], out _))
            .OrderByDescending(dir => Version.Parse(Path.GetFileName(dir).Split('-')[0]))
            .ToArray();
        Assert.NotEmpty(candidates);
        // Several versions can coexist; only the one whose hostfxr matches the debuggee is
        // loadable, so filter by the PE machine rather than trusting the newest directory.
        var expected = MachineFor(architecture);
        var fxr = candidates.FirstOrDefault(dir => IsPeFor(Path.Combine(dir, "hostfxr.dll"), expected));
        Assert.True(fxr != null, $"No {architecture} hostfxr.dll exists under {fxrRoot}");
        return Path.Combine(fxr!, "hostfxr.dll");
    }

    static bool IsPeFor(string path, System.Reflection.PortableExecutable.Machine machine)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
            return pe.PEHeaders.CoffHeader.Machine == machine;
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException)
        {
            return false;
        }
    }

    static async Task<string> RunToolAsync(string fileName, string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(fileName) {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // cmd.exe's /c needs its command line verbatim; ArgumentList would re-quote it
        if (fileName == "cmd.exe") startInfo.Arguments = string.Join(" ", arguments);
        else foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"{fileName} failed ({process.ExitCode}): {await stdout}{await stderr}");
        return await stdout;
    }

    [Fact]
    public async Task DebuggerService_IsRegisteredByAddIn()
    {
        var info = await _app.InvokeAsync("od.debug.service-info");

        Assert.True(info.GetProperty("available").GetBoolean());
        Assert.Equal("ICSharpCode.SharpDevelop.Services.WindowsDebugger", info.GetProperty("typeName").GetString());
        Assert.False(info.GetProperty("isDebugging").GetBoolean());

        var pads = await _app.InvokeAsync("od.pads");
        Assert.Contains(pads.EnumerateArray(), p => p.GetProperty("className").GetString() == "ICSharpCode.SharpDevelop.Gui.Pads.BreakPointsPad");
        Assert.Contains(pads.EnumerateArray(), p => p.GetProperty("className").GetString() == "ICSharpCode.SharpDevelop.Gui.Pads.CallStackPad");
        Assert.Contains(pads.EnumerateArray(), p => p.GetProperty("className").GetString() == "ICSharpCode.SharpDevelop.Gui.Pads.LocalVarPad");
        Assert.Contains(pads.EnumerateArray(), p => p.GetProperty("className").GetString() == "ICSharpCode.SharpDevelop.Gui.Pads.ThreadsPad");
        Assert.Contains(pads.EnumerateArray(), p => p.GetProperty("className").GetString() == "ICSharpCode.SharpDevelop.Gui.Pads.LoadedModulesPad");
    }

    // Unloading the project under the debugger stops the session and forgets its breakpoints, the
    // same cleanup Visual Studio performs when a debugging project is unloaded.
    [Fact]
    public async Task UnloadingTheDebuggedProject_StopsTheSessionAndRemovesItsBreakpoints()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        var project = Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "DebugTestApp.csproj");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        Assert.True((await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine)).GetProperty("success").GetBoolean());

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.True((await _app.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean());

            var unload = await _app.InvokeAsync("od.project.unload", project);
            Assert.True(unload.GetProperty("success").GetBoolean(), unload.ToString());

            Assert.False((await _app.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean());
            var breakpoints = await _app.InvokeAsync("od.debug.breakpoints");
            Assert.DoesNotContain(breakpoints.GetProperty("breakpoints").EnumerateArray(),
                breakpoint => Normalize(breakpoint.GetProperty("file").GetString()).EndsWith("DebugTestApp/Program.cs"));
        }
        finally
        {
            try { await _app.InvokeAsync("od.debug.stop"); } catch (Exception) { }
            // The unloaded state is recorded in the solution's per-user preferences, like Visual Studio's, so a later
            // test reopening DebugTestApp would get the UnloadedProject placeholder and fail to start it
            // (VisualizerObjectSource_RunsInTheDebuggee: NotSupportedException from DefaultProjectBehavior.CreateStartInfo).
            try { await _app.InvokeAsync("od.project.reload", project); } catch (Exception) { }
            await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        }
    }

    // A debugger visualizer's object source runs in the program being debugged (VS's VisualizerObjectSource): the
    // debugger evaluates a reflection call into the object source agent, which loads the source and sends its data
    // back as base64 text. ToStringObjectSource sends the visualized value's whole text.
    [Fact]
    public async Task VisualizerObjectSource_RunsInTheDebuggee()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        string agent = FindAgent(Path.GetDirectoryName(_app.DebugTestProjectPath)!);

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        Assert.True((await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine)).GetProperty("success").GetBoolean());

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            // The expressions EvaluatorObjectSourceChannel.TransferExpressions builds (EvaluatorObjectSourceChannelTests pins
            // them): the arguments go into AppDomain data slots, then a parameterless agent entry point runs.
            const string slot = "OpenDevelop.DebuggerVisualizers.ObjectSource.";
            string[] steps = {
                "System.AppDomain.CurrentDomain.SetData(@\"" + slot + "SourceAssembly\", @\"" + agent + "\")",
                "System.AppDomain.CurrentDomain.SetData(@\"" + slot + "SourceType\", @\"OpenDevelop.DebuggerVisualizers.ToStringObjectSource\")",
                "System.AppDomain.CurrentDomain.SetData(@\"" + slot + "Target\", (object)(greeting))",
                "System.AppDomain.CurrentDomain.SetData(@\"" + slot + "Message\", null)",
                "(string)System.Reflection.Assembly.LoadFrom(@\"" + agent + "\").GetType(@\"OpenDevelop.DebuggerVisualizers.ObjectSourceAgent\")"
                    + ".GetMethod(@\"TransferPending\").Invoke(null, null)",
            };
            System.Text.Json.JsonElement evaluated = default;
            foreach (string step in steps)
                evaluated = await _app.InvokeAsync("od.debug.evaluate", step);
            string value = evaluated.GetProperty("Value").GetString()!;
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(value.Trim().Trim('"'), "^[A-Za-z0-9+/]*={0,2}$"), evaluated.ToString());
            byte[] data = Convert.FromBase64String(value.Trim().Trim('"'));
            Assert.Equal("Hello, Debugger!", System.Text.Encoding.UTF8.GetString(data));

            // The value's type's module and version (VisualizerTargetModule's expressions, pinned in EvaluatorObjectSourceChannelTests).
            var module = await _app.InvokeAsync("od.debug.evaluate", "(greeting).GetType().Module.Name");
            Assert.Equal("\"System.Private.CoreLib.dll\"", module.GetProperty("Value").GetString()!.Trim());
            var version = await _app.InvokeAsync("od.debug.evaluate", "(greeting).GetType().Assembly.GetName().Version.ToString()");
            Assert.True(Version.TryParse(version.GetProperty("Value").GetString()!.Trim().Trim('"'), out _), version.ToString());
        }
        finally
        {
            try { await _app.InvokeAsync("od.debug.stop"); } catch (Exception) { }
            await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        }
    }

    // The agent deployed beside the Debugger add-in, in the repository the fixture project lives in.
    static string FindAgent(string from)
    {
        for (var dir = new DirectoryInfo(from); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "AddIns", "Debugger", "OpenDevelop.DebuggerVisualizers.ObjectSource.dll");
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("The object source agent is not deployed; build Debugger.AddIn first.");
    }

    [Fact]
    public async Task BreakpointHit_ExposesInspectionPadsThreadsModulesAndOutput()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        var breakpoint = await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);
        Assert.True(breakpoint.GetProperty("success").GetBoolean());
        Assert.Contains(breakpoint.GetProperty("lines").EnumerateArray(), l => l.GetInt32() == breakpointLine);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.EndsWith("Program.cs", Normalize(start.GetProperty("currentFile").GetString()));
            Assert.Equal(breakpointLine, start.GetProperty("currentLine").GetInt32());

            var stack = await _app.InvokeAsync("od.debug.call-stack");
            Assert.Contains(stack.EnumerateArray(), f => f.GetProperty("Name").GetString()!.Contains("Main"));

            var locals = await _app.InvokeAsync("od.debug.locals");
            Assert.Contains(locals.EnumerateArray(), v =>
                v.GetProperty("Name").GetString() == "greeting"
                && v.GetProperty("Value").GetString()!.Contains("Hello, Debugger!"));
            Assert.Contains(locals.EnumerateArray(), v =>
                v.GetProperty("Name").GetString() == "answer"
                && v.GetProperty("Value").GetString()!.Contains("42"));

            var evaluated = await _app.InvokeAsync("od.debug.evaluate", "answer");
            Assert.Equal("answer", evaluated.GetProperty("Name").GetString());
            Assert.Contains("42", evaluated.GetProperty("Value").GetString());

            var breakpointPad = await _app.InvokeAsync("od.debug.pad-snapshot", "BreakPointsPad");
            Assert.True(breakpointPad.GetProperty("found").GetBoolean());
            Assert.Contains(breakpointPad.GetProperty("items").EnumerateArray(), i =>
                Normalize(i.GetProperty("File").GetString()).EndsWith("Program.cs")
                && i.GetProperty("Line").GetInt32() == breakpointLine);

            var callStackPad = await _app.InvokeAsync("od.debug.pad-snapshot", "CallStackPad");
            Assert.True(callStackPad.GetProperty("found").GetBoolean());
            Assert.Contains(callStackPad.GetProperty("items").EnumerateArray(), f =>
                f.GetProperty("Name").GetString()!.Contains("Main"));

            var localsPad = await _app.InvokeAsync("od.debug.pad-snapshot", "LocalVarPad");
            Assert.True(localsPad.GetProperty("found").GetBoolean());
            Assert.Contains(localsPad.GetProperty("items").EnumerateArray(), v =>
                v.GetProperty("Name").GetString() == "answer"
                && v.GetProperty("Value").GetString()!.Contains("42"));

            var threadsPad = await _app.InvokeAsync("od.debug.pad-snapshot", "ThreadsPad");
            Assert.True(threadsPad.GetProperty("found").GetBoolean());
            Assert.NotEmpty(threadsPad.GetProperty("items").EnumerateArray());

            var modulesPad = await _app.InvokeAsync("od.debug.pad-snapshot", "LoadedModulesPad");
            Assert.True(modulesPad.GetProperty("found").GetBoolean());
            Assert.Equal(JsonValueKind.Array, modulesPad.GetProperty("items").ValueKind);

            var threads = await _app.InvokeAsync("od.debug.threads");
            Assert.NotEmpty(threads.EnumerateArray());

            var modules = await _app.InvokeAsync("od.debug.modules");
            Assert.NotEmpty(modules.EnumerateArray());

            // The Output pad is shown by the debug layout switch, which completes asynchronously.
            JsonElement output = default;
            await OpenDevelopAppFixture.PollUntilAsync(async () => {
                output = await _app.InvokeAsync("od.debug.output");
                return output.GetProperty("isOutputVisible").GetBoolean();
            }, TimeSpan.FromSeconds(30));
            Assert.NotEmpty(output.GetProperty("text").GetString()!);
            Assert.Equal("Debug", output.GetProperty("selectedCategory").GetString());
            Assert.True(output.GetProperty("isOutputVisible").GetBoolean());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    // Visual Studio's format specifiers in an expression, and Hexadecimal Display for the variable windows.
    [Fact]
    public async Task FormatSpecifiers_AndHexadecimalDisplay_FormatTheValues()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "Console.WriteLine(many.Length + odd.Count());");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);
        await _app.InvokeAsync("od.debug.hex-display", "off");
        async Task<string> EvaluateAsync(string expression)
            => (await _app.InvokeAsync("od.debug.evaluate", expression)).GetProperty("Value").GetString()!;
        async Task<string> SecondItemAsync()
        {
            var range = await _app.InvokeAsync("od.debug.locals-pad.children", "many/[0..99]");
            Assert.True(range.GetProperty("success").GetBoolean(), range.ToString());
            return range.GetProperty("children")[1].GetProperty("Value").GetString()!;
        }
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            Assert.Equal("0x000000fa", await EvaluateAsync("many.Length,h"));
            Assert.Equal("0x000000FA", await EvaluateAsync("many.Length,X"));
            Assert.Equal("Ada", await EvaluateAsync("people[0].Key,nq"));
            Assert.Equal("\"Ada\"", await EvaluateAsync("people[0].Key"));
            Assert.Equal("1", await SecondItemAsync());

            // Hexadecimal Display: the variable windows and the expressions, unless one asks for decimal
            Assert.True((await _app.InvokeAsync("od.debug.hex-display", "on")).GetProperty("hex").GetBoolean());
            Assert.Equal("0x000000fa", await EvaluateAsync("many.Length"));
            Assert.Equal("250", await EvaluateAsync("many.Length,d"));
            Assert.Equal("0x00000001", await SecondItemAsync());

            Assert.False((await _app.InvokeAsync("od.debug.hex-display", "off")).GetProperty("hex").GetBoolean());
            Assert.Equal("250", await EvaluateAsync("many.Length"));
            Assert.Equal("1", await SecondItemAsync());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.hex-display", "off");
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    [Fact]
    public async Task CollectionVisualizer_TablesTheMembersOfTheItems_AndFiltersAndExportsThem()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "Console.WriteLine(many.Length + odd.Count());");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);
        var csv = Path.Combine(Path.GetTempPath(), "od-collection-" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            static string[][] Rows(JsonElement grid) => grid.GetProperty("rows").EnumerateArray()
                .Select(row => row.EnumerateArray().Select(cell => cell.GetString()!).ToArray()).ToArray();

            // Items with members: a column per member.
            var people = await _app.InvokeAsync("od.debug.visualizer.inspect", "people", "Collection visualizer");
            Assert.True(people.GetProperty("success").GetBoolean(), people.ToString());
            var columns = people.GetProperty("columns").EnumerateArray().Select(x => x.GetString()).ToList();
            Assert.Equal("Index", columns[0]);
            int key = columns.IndexOf("Key"), value = columns.IndexOf("Value");
            Assert.True(key > 0 && value > 0, people.ToString());
            var rows = Rows(people);
            Assert.Equal(2, rows.Length);
            Assert.Equal("[0]", rows[0][0]);
            Assert.Contains("Ada", rows[0][key]);
            Assert.Equal("36", rows[0][value]);

            // Filtered, and exported as filtered.
            var filtered = await _app.InvokeAsync("od.debug.visualizer.inspect", "people", "Collection visualizer", "linus", csv);
            rows = Rows(filtered);
            Assert.Single(rows);
            Assert.Contains("Linus, Jr.", rows[0][key]);
            var lines = File.ReadAllLines(csv);
            Assert.Equal(2, lines.Length);
            Assert.Contains("Key", lines[0]);
            // The comma and the quotes of the value are quoted as CSV does.
            Assert.Contains("\"\"Linus, Jr.\"\"", lines[1]);

            // A long array through its ranges, and a query through its Results.
            var many = await _app.InvokeAsync("od.debug.visualizer.inspect", "many", "Collection visualizer");
            Assert.Equal(250, Rows(many).Length);
            Assert.Equal(new[] { "[249]", "249" }, Rows(many)[249]);
            var odd = await _app.InvokeAsync("od.debug.visualizer.inspect", "odd", "Collection visualizer");
            Assert.Equal(125, Rows(odd).Length);
        }
        finally
        {
            File.Delete(csv);
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    [Fact]
    public async Task LocalsWindow_SplitsALongArrayIntoRanges_AndEnumeratesAQueryInResults()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "Console.WriteLine(many.Length + odd.Count());");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.Equal(breakpointLine, start.GetProperty("currentLine").GetInt32());
            static string[] Names(JsonElement result) => result.GetProperty("children").EnumerateArray().Select(c => c.GetProperty("Name").GetString()!).ToArray();

            // 250 elements: three ranges, of 100, 100 and 50.
            var many = await _app.InvokeAsync("od.debug.locals-pad.children", "many");
            Assert.True(many.GetProperty("success").GetBoolean(), many.ToString());
            Assert.Equal(new[] { "[0..99]", "[100..199]", "[200..249]" }, Names(many));
            var last = await _app.InvokeAsync("od.debug.locals-pad.children", "many/[200..249]");
            Assert.True(last.GetProperty("success").GetBoolean(), last.ToString());
            Assert.Equal(50, last.GetProperty("count").GetInt32());
            Assert.Equal("[249]", Names(last)[^1]);
            Assert.Equal("249", last.GetProperty("children")[49].GetProperty("Value").GetString());

            // A query: its fields in Raw View, and its items once Results is expanded.
            var odd = await _app.InvokeAsync("od.debug.locals-pad.children", "odd");
            Assert.True(odd.GetProperty("success").GetBoolean(), odd.ToString());
            Assert.Contains("Raw View", Names(odd));
            Assert.Contains("Results", Names(odd));
            var results = await _app.InvokeAsync("od.debug.locals-pad.children", "odd/Results");
            Assert.True(results.GetProperty("success").GetBoolean(), results.ToString());
            // The odd numbers below 250: 125 of them, in two ranges (the view's Items array is shown in place of itself).
            Assert.Equal(new[] { "[0..99]", "[100..124]" }, Names(results));
            var tail = await _app.InvokeAsync("od.debug.locals-pad.children", "odd/Results/[100..124]");
            Assert.True(tail.GetProperty("success").GetBoolean(), tail.ToString());
            Assert.Equal("249", tail.GetProperty("children")[24].GetProperty("Value").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task JsonAndImageVisualizers_ShowAJsonStringAndTheImageABytesArrayHolds()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        // A 1x1 PNG.
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            static string[] Names(JsonElement result) => result.GetProperty("availableVisualizers").EnumerateArray().Select(x => x.GetString()!).ToArray();

            // A string holding JSON: its properties and items as a tree, and the text indented.
            var json = await _app.InvokeAsync("od.debug.visualizer.inspect", "\"{\\\"name\\\":\\\"OpenDevelop\\\",\\\"tags\\\":[\\\"ide\\\",\\\"debugger\\\"]}\"", "JSON visualizer");
            Assert.True(json.GetProperty("success").GetBoolean(), json.ToString());
            Assert.Contains("Text visualizer", Names(json));
            Assert.Equal(new[] { "JSON : {2}", "  name : \"OpenDevelop\"", "  tags : [2]", "    [0] : \"ide\"", "    [1] : \"debugger\"" },
                json.GetProperty("rows").EnumerateArray().Select(r => r.GetString()).ToArray());
            Assert.Contains("\"name\": \"OpenDevelop\"", json.GetProperty("text").GetString());

            // The text visualizer shows the string itself, not the quoted literal the debugger lists.
            var text = await _app.InvokeAsync("od.debug.visualizer.inspect", "\"say \\\"hi\\\"\"", "Text visualizer");
            Assert.True(text.GetProperty("success").GetBoolean(), text.ToString());
            Assert.Equal("say \"hi\"", text.GetProperty("text").GetString());
            Assert.DoesNotContain("JSON visualizer", Names(text));

            // A string holding HTML: its text, highlighted, and the page for the browser (the action takes the address instead).
            const string page = "<p class=\"é\">one</p>";
            var html = await _app.InvokeAsync("od.debug.visualizer.inspect", "\"" + page.Replace("\"", "\\\"") + "\"", "HTML visualizer");
            Assert.True(html.GetProperty("success").GetBoolean(), html.ToString());
            Assert.Equal(page, html.GetProperty("text").GetString());
            Assert.Equal("html", html.GetProperty("highlighting").GetString());
            string opened = new Uri(html.GetProperty("openedInBrowser").GetString()!).LocalPath;
            Assert.Equal(page, File.ReadAllText(opened));
            File.Delete(opened);

            // A byte array: the picture it holds.
            var image = await _app.InvokeAsync("od.debug.visualizer.inspect", $"System.Convert.FromBase64String(\"{png}\")", "Image visualizer");
            Assert.True(image.GetProperty("success").GetBoolean(), image.ToString());
            Assert.Contains("Collection visualizer", Names(image));
            var size = image.GetProperty("rows")[0];
            Assert.Equal(1, size.GetProperty("Width").GetInt32());
            Assert.Equal(1, size.GetProperty("Height").GetInt32());
            Assert.StartsWith("1 × 1 pixels", image.GetProperty("text").GetString());

            // Bytes that are no picture say so.
            var notImage = await _app.InvokeAsync("od.debug.visualizer.inspect", "System.Text.Encoding.UTF8.GetBytes(\"not a picture\")", "Image visualizer");
            Assert.True(notImage.GetProperty("success").GetBoolean(), notImage.ToString());
            Assert.Equal("These bytes are not an image that can be shown.", notImage.GetProperty("text").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task SharpDbgVisualizers_OfferAndRenderTextXmlAndCollectionValues()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        var breakpoint = await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);
        Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            var text = await _app.InvokeAsync("od.debug.visualizer.inspect", "greeting", "Text visualizer");
            Assert.True(text.GetProperty("success").GetBoolean(), text.ToString());
            Assert.Contains("Text visualizer", text.GetProperty("availableVisualizers").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal("greeting", text.GetProperty("title").GetString());
            Assert.Contains("Hello, Debugger!", text.GetProperty("text").GetString());

            var xml = await _app.InvokeAsync("od.debug.visualizer.inspect", "xml", "XML visualizer");
            Assert.True(xml.GetProperty("success").GetBoolean(), xml.ToString());
            Assert.Contains("Text visualizer", xml.GetProperty("availableVisualizers").EnumerateArray().Select(x => x.GetString()));
            Assert.Contains("XML visualizer", xml.GetProperty("availableVisualizers").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal("xml", xml.GetProperty("title").GetString());
            Assert.Contains("<root><item>visualizer</item></root>", xml.GetProperty("text").GetString());
            Assert.Contains("XML", xml.GetProperty("highlighting").GetString(), StringComparison.OrdinalIgnoreCase);

            var grid = await _app.InvokeAsync("od.debug.visualizer.inspect", "numbers", "Collection visualizer");
            Assert.True(grid.GetProperty("success").GetBoolean(), grid.ToString());
            Assert.Equal(new[] { "Collection visualizer" }, grid.GetProperty("availableVisualizers").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal("numbers", grid.GetProperty("title").GetString());
            Assert.Equal(new[] { "Index", "Value" }, grid.GetProperty("columns").EnumerateArray().Select(x => x.GetString()));
            Assert.Contains(grid.GetProperty("rows").EnumerateArray(), row =>
                row[0].GetString() == "[0]" && row[1].GetString()!.Contains("7"));
            Assert.Contains(grid.GetProperty("rows").EnumerateArray(), row =>
                row[0].GetString() == "[1]" && row[1].GetString()!.Contains("11"));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task LocalsPad_EditsAValueInTheDebuggee()
    {
        var program = ProgramPath;
        var callLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, callLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            // Typed into the Locals window's value cell, as the user does: the debuggee's variable changes (DAP setVariable).
            var set = await _app.InvokeAsync("od.debug.locals-pad.set-value", "answer", "40 + 2 * 3");
            Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());
            Assert.Equal("46", set.GetProperty("Value").GetString());
            Assert.Equal("46", set.GetProperty("EditableValue").GetString());
            var read = await _app.InvokeAsync("od.debug.evaluate", "answer");
            Assert.Equal("46", read.GetProperty("Value").GetString());

            // A value the debuggee refuses leaves the variable as it was.
            var refused = await _app.InvokeAsync("od.debug.locals-pad.set-value", "answer", "\"not a number\"");
            Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());
            Assert.Equal("46", refused.GetProperty("EditableValue").GetString());
            Assert.Equal("46", (await _app.InvokeAsync("od.debug.evaluate", "answer")).GetProperty("Value").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task LocalsPad_EditsAnElementOfAnExpandedValue_AndKeepsItExpanded()
    {
        var program = ProgramPath;
        var callLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, callLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            var set = await _app.InvokeAsync("od.debug.locals-pad.set-value", "numbers/[1]", "answer - 2");
            Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());
            Assert.Equal("40", set.GetProperty("Value").GetString());
            Assert.Equal("40", (await _app.InvokeAsync("od.debug.evaluate", "numbers[1]")).GetProperty("Value").GetString());
            // The edit refreshes the window, which builds its tree anew.
            Assert.Equal(new[] { "numbers" }, set.GetProperty("expanded").EnumerateArray().Select(x => x.GetString()));

            // So does a step. The array is still expanded, and its element can be edited again.
            await _app.InvokeAsync("od.debug.step-over");
            var again = await _app.InvokeAsync("od.debug.locals-pad.set-value", "answer", "1");
            Assert.True(again.GetProperty("success").GetBoolean(), again.ToString());
            Assert.Equal(new[] { "numbers" }, again.GetProperty("expanded").EnumerateArray().Select(x => x.GetString()));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task VisualBasicProgram_EvaluatesVisualBasicExpressions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "opendevelop-vb-debug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var projectPath = Path.Combine(directory, "VbDebuggee.vbproj");
        var source = Path.Combine(directory, "Program.vb");
        File.WriteAllText(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        File.WriteAllText(source, "Module Program\n    Function Twice(value As Integer) As Integer\n        Return value * 2\n    End Function\n\n    Sub Main()\n        Dim numbers = New Integer() {1, 2, 3}\n        Dim name As String = Nothing\n        System.Console.WriteLine(Twice(numbers(1)))\n    End Sub\nEnd Module\n");
        try
        {
            using (var build = Process.Start(new ProcessStartInfo("dotnet") {
                ArgumentList = { "build", projectPath, "-c", "Debug", "--nologo" },
                WorkingDirectory = directory,
                RedirectStandardOutput = true
            })!)
            {
                var output = await build.StandardOutput.ReadToEndAsync();
                await build.WaitForExitAsync();
                Assert.True(build.ExitCode == 0, output);
            }

            var opened = await _app.ReopenSolutionAsync(projectPath);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            await _app.InvokeAsync("od.open-file", source);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            await _app.InvokeAsync("od.debug.set-breakpoint", source, FindLine(source, "System.Console.WriteLine(Twice(numbers(1)))"));
            var start = await _app.InvokeAsync("od.debug.start", projectPath, true, 60);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            // None of these is C#: parentheses index an array, and the operators and conversions are Visual Basic's.
            async Task AssertValue(string expected, string expression)
            {
                var result = await _app.InvokeAsync("od.debug.evaluate", expression);
                Assert.True(result.TryGetProperty("Value", out var value) && value.GetString() == expected, $"{expression}: {result}");
            }
            await AssertValue("2", "numbers(1)");
            await AssertValue("6", "Twice(numbers(2))");
            await AssertValue("true", "name Is Nothing AndAlso numbers.Length <> 2");
            await AssertValue("7", "CInt(\"7\")");
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task RoslynComponentProfile_StopsInTheSourceGenerator_WhileTheCompilerRunsIt()
    {
        // A source generator, the app that uses it, and the generator's DebugRoslynComponent launch profile, as Visual Studio's
        // "Roslyn Component" template writes them.
        var directory = Path.Combine(Path.GetTempPath(), "opendevelop-roslyn-component-" + Guid.NewGuid().ToString("N"));
        var generatorProject = Path.Combine(directory, "Gen", "Gen.csproj");
        var generator = Path.Combine(directory, "Gen", "HelloGenerator.cs");
        var appProject = Path.Combine(directory, "App", "App.csproj");
        Directory.CreateDirectory(Path.Combine(directory, "Gen", "Properties"));
        Directory.CreateDirectory(Path.Combine(directory, "App"));
        File.WriteAllText(generatorProject, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>netstandard2.0</TargetFramework><IsRoslynComponent>true</IsRoslynComponent><EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules><LangVersion>latest</LangVersion></PropertyGroup>
              <ItemGroup><PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.14.0" PrivateAssets="all" /></ItemGroup>
            </Project>
            """);
        File.WriteAllText(generator, """
            using Microsoft.CodeAnalysis;

            namespace Gen
            {
                [Generator]
                public sealed class HelloGenerator : IIncrementalGenerator
                {
                    public void Initialize(IncrementalGeneratorInitializationContext context)
                    {
                        context.RegisterPostInitializationOutput(output =>
                        {
                            var source = "namespace Generated { public static class Hello { public const string Text = \"from the generator\"; } }";
                            output.AddSource("Hello.g.cs", source);
                        });
                    }
                }
            }
            """);
        File.WriteAllText(Path.Combine(directory, "Gen", "Properties", "launchSettings.json"),
            """{ "profiles": { "Gen": { "commandName": "DebugRoslynComponent", "targetProject": "../App/App.csproj" } } }""");
        File.WriteAllText(appProject, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Gen/Gen.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" /></ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(directory, "App", "Program.cs"), "System.Console.WriteLine(Generated.Hello.Text);\n");
        try
        {
            using (var build = Process.Start(new ProcessStartInfo("dotnet") {
                ArgumentList = { "build", appProject, "-c", "Debug", "--nologo" },
                WorkingDirectory = directory,
                RedirectStandardOutput = true
            })!)
            {
                var output = await build.StandardOutput.ReadToEndAsync();
                await build.WaitForExitAsync();
                Assert.True(build.ExitCode == 0, output);
            }

            var opened = await _app.ReopenSolutionAsync(generatorProject);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            await _app.InvokeAsync("od.open-file", generator);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            var line = FindLine(generator, "output.AddSource(\"Hello.g.cs\", source);");
            await _app.InvokeAsync("od.debug.set-breakpoint", generator, line);

            // F5 on the generator project: the compiler of the selected SDK compiles App with the generator loaded, and stops in it.
            var start = await _app.InvokeAsync("od.debug.start", generatorProject, true, 120);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.Equal(line, start.GetProperty("currentLine").GetInt32());
            Assert.EndsWith("HelloGenerator.cs", start.GetProperty("currentFile").GetString());
            var value = await _app.InvokeAsync("od.debug.evaluate", "source.Contains(\"from the generator\")");
            Assert.True(value.TryGetProperty("Value", out var text) && text.GetString() == "true", value.ToString());

            // Going on, the compiler finishes and the session ends.
            await _app.InvokeAsync("od.debug.continue");
            JsonElement state = default;
            for (int i = 0; i < 120; i++)
            {
                state = await _app.InvokeAsync("od.debug.service-info");
                if (!state.GetProperty("isDebugging").GetBoolean())
                    break;
                await Task.Delay(500);
            }
            Assert.False(state.GetProperty("isDebugging").GetBoolean(), state.ToString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task FunctionBreakpoint_StopsWhenTheMethodIsEntered()
    {
        var program = ProgramPath;
        var declaration = FindLine(program, "static string ComputeGreeting(string name)");
        var firstLine = FindLine(program, "var result = $\"Hello, {name}!\";");
        const string toolbar = "/SharpDevelop/Pads/BreakpointPad/Toolbar";
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        try
        {
            // New Function Breakpoint on the Breakpoints window's toolbar, with the method's name typed into its prompt.
            await _app.InvokeAsync("od.test.queue-dialog-answer", "input", "[\"ComputeGreeting\"]");
            var added = await _app.InvokeAsync("od.menu.invoke-path", toolbar, "Debugger.AddIn.NewFunctionBreakpointCommand");
            Assert.True(added.GetProperty("ran").GetBoolean(), added.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await _app.InvokeAsync("od.debug.pad-snapshot", "BreakPointsPad")).ToString().Contains("\"Function\":\"ComputeGreeting\""),
                TimeSpan.FromSeconds(10)), "The Breakpoints window does not list the function breakpoint.");

            // The program stops on entering the method, with no line breakpoint in it.
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            // The method's entry: its opening brace in a Debug build, or its first statement.
            Assert.InRange(start.GetProperty("currentLine").GetInt32(), declaration + 1, firstLine);
            var snapshot = (await _app.InvokeAsync("od.debug.pad-snapshot", "BreakPointsPad")).ToString();
            Assert.Contains("\"IsHealthy\":true", snapshot);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.menu.invoke-path", toolbar, "Debugger.AddIn.DeleteAllBreakpointsCommand");
        }
    }

    [Fact]
    public async Task QuickWatch_EvaluatesTheWordAtTheCaret_AndAddsItToTheWatchWindow()
    {
        var program = ProgramPath;
        var callLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, callLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            // Caret inside "numbers", then Debug > QuickWatch (Shift+F9).
            await _app.InvokeAsync("od.open-file", program);
            var text = File.ReadAllText(program);
            int offset = text.IndexOf("var numbers", StringComparison.Ordinal) + "var num".Length;
            var caret = await _app.InvokeAsync("od.editor.select", offset, 0);
            Assert.True(caret.GetProperty("success").GetBoolean(), caret.ToString());
            // The command is enabled once the IDE's context says the program is paused.
            JsonElement ran = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "Debugger.AddIn.QuickWatchCommand");
                return ran.TryGetProperty("ran", out var r) && r.GetBoolean();
            }, TimeSpan.FromSeconds(30)), "QuickWatch did not run: " + ran);
            JsonElement state = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (state = await _app.InvokeAsync("od.debug.quickwatch")).GetProperty("open").GetBoolean(), TimeSpan.FromSeconds(10)), "QuickWatch did not open.");
            Assert.Equal("numbers", state.GetProperty("expression").GetString());
            Assert.Contains("int[]", state.GetProperty("value").GetProperty("Type").GetString());
            Assert.True(state.GetProperty("value").GetProperty("HasChildren").GetBoolean(), state.ToString());

            // Another expression, Reevaluate, then Add Watch.
            state = await _app.InvokeAsync("od.debug.quickwatch", "set", "answer + 1");
            Assert.Equal("43", state.GetProperty("value").GetProperty("Value").GetString());
            await _app.InvokeAsync("od.debug.quickwatch", "add-watch");
            var watch = await _app.InvokeAsync("od.debug.pad-snapshot", "WatchPad");
            Assert.Contains(watch.GetProperty("items").EnumerateArray(), i => i.GetProperty("Name").GetString() == "answer + 1");
        }
        finally
        {
            await _app.InvokeAsync("od.debug.quickwatch", "close");
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task PinnedDataTips_StayOnTheirLines_AndFollowEachStop()
    {
        var program = ProgramPath;
        var answerLine = FindLine(program, "var answer = 42;");
        var callLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.pinned-datatips", "clear");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, callLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            static string[] Shown(JsonElement r) => r.GetProperty("shown").EnumerateArray().Select(t => t.GetProperty("Text").GetString()!).ToArray();

            // Hovering a variable shows its data tip.
            var tip = await _app.InvokeAsync("od.editor.tooltip", (await File.ReadAllTextAsync(program)).IndexOf("answer = 42", StringComparison.Ordinal) + 1);
            Assert.Equal("DebuggerTooltipControl", tip.GetProperty("type").GetString());

            // The data tip of "answer", pinned: it stays at the end of its line with the value.
            var pins = await _app.InvokeAsync("od.debug.pinned-datatips", "pin-from-tooltip", program, answerLine, "answer");
            Assert.Equal(new[] { "answer = 42" }, Shown(pins));
            pins = await _app.InvokeAsync("od.debug.pinned-datatips", "pin-from-tooltip", program, callLine, "message");
            Assert.Equal(new[] { "answer = 42", "message = null" }, Shown(pins));

            // Read again at the next stop.
            await _app.InvokeAsync("od.debug.step-over");
            JsonElement after = default;
            for (int i = 0; i < 20; i++)
            {
                after = await _app.InvokeAsync("od.debug.pinned-datatips");
                if (Shown(after).Contains("message = \"Hello, World!\""))
                    break;
                await Task.Delay(250);
            }
            Assert.Equal(new[] { "answer = 42", "message = \"Hello, World!\"" }, Shown(after));

            // A comment, typed after pressing the tip's comment button, shows under it.
            static string[] Comments(JsonElement r) => r.GetProperty("shown").EnumerateArray().Select(t => t.GetProperty("Comment").GetString()!).ToArray();
            pins = await _app.InvokeAsync("od.debug.pinned-datatips", "comment", "", 0, "message", "the greeting | to check");
            Assert.True(pins.GetProperty("success").GetBoolean(), pins.ToString());
            Assert.Equal(new[] { "", "the greeting | to check" }, Comments(pins));
            Assert.Equal(new[] { "answer = 42", "message = \"Hello, World!\"" }, Shown(pins));

            // Its button unpins one; the others stay for the next debugging session, with their comments.
            pins = await _app.InvokeAsync("od.debug.pinned-datatips", "unpin", "", 0, "answer");
            Assert.Equal(new[] { "message" }, pins.GetProperty("pins").EnumerateArray().Select(p => p.GetProperty("Expression").GetString()).ToArray());
            await _app.InvokeAsync("od.debug.stop");
            pins = await _app.InvokeAsync("od.debug.pinned-datatips");
            Assert.Empty(Shown(pins));
            start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            pins = await _app.InvokeAsync("od.debug.pinned-datatips");
            Assert.Equal(new[] { "message = null" }, Shown(pins));
            Assert.Equal(new[] { "the greeting | to check" }, Comments(pins));

            // An empty comment takes it away.
            pins = await _app.InvokeAsync("od.debug.pinned-datatips", "comment", "", 0, "message", "");
            Assert.Equal(new[] { "" }, Comments(pins));
            Assert.Equal("", pins.GetProperty("pins")[0].GetProperty("Comment").GetString());

            // Debug > Clear All DataTips.
            var cleared = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "Debugger.AddIn.ClearAllDataTipsCommand");
            Assert.True(cleared.GetProperty("ran").GetBoolean(), cleared.ToString());
            pins = await _app.InvokeAsync("od.debug.pinned-datatips");
            Assert.Empty(pins.GetProperty("pins").EnumerateArray());
            Assert.Empty(Shown(pins));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.pinned-datatips", "clear");
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task PerfTip_ShowsTheTimeAStepTook_AtTheEndOfTheLine()
    {
        var program = ProgramPath;
        var startLine = FindLine(program, "var answer = 42;");
        const string options = "Debugger.AddIn.Options.DebuggingOptionsProvider";
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, startLine);
        try
        {
            async Task<JsonElement> PerfTipAsync(int expectedLine)
            {
                JsonElement tip = default;
                for (int i = 0; i < 20; i++)
                {
                    tip = await _app.InvokeAsync("od.debug.perftip");
                    if (tip.GetProperty("line").GetInt32() == expectedLine)
                        break;
                    await Task.Delay(250);
                }
                return tip;
            }

            // The first stop follows the launch, not a step: nothing to time.
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            var tip = await _app.InvokeAsync("od.debug.perftip");
            Assert.Equal(JsonValueKind.Null, tip.GetProperty("text").ValueKind);

            // A step: its time at the end of the line it stopped on.
            var stepped = await _app.InvokeAsync("od.debug.step-over");
            int line = stepped.GetProperty("currentLine").GetInt32();
            Assert.Equal(startLine + 1, line);
            tip = await PerfTipAsync(line);
            Assert.Equal(line, tip.GetProperty("line").GetInt32());
            Assert.Matches(@"^≤ [\d,]+ms elapsed$", tip.GetProperty("text").GetString());

            // Another editor in front: the tip goes; a step that brings the program's file back shows the next one there.
            await _app.InvokeAsync("od.open-file", _app.DebugTestProjectPath);
            tip = await PerfTipAsync(0);
            Assert.Equal(0, tip.GetProperty("line").GetInt32());
            stepped = await _app.InvokeAsync("od.debug.step-over");
            line = stepped.GetProperty("currentLine").GetInt32();
            tip = await PerfTipAsync(line);
            Assert.Equal(line, tip.GetProperty("line").GetInt32());

            // Turned off in Tools > Options > Debugging, a step shows none.
            var saved = await _app.InvokeAsync("od.options.extension-page-save", options, "showPerfTips", "False");
            Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
            await _app.InvokeAsync("od.debug.step-over");
            await Task.Delay(1000);
            tip = await _app.InvokeAsync("od.debug.perftip");
            Assert.Equal(0, tip.GetProperty("line").GetInt32());
        }
        finally
        {
            await _app.InvokeAsync("od.options.extension-page-save", options, "showPerfTips", "True");
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task InlineInfo_ShowsTheValuesAfterTheLines_AndFadesWhatWillNotRun()
    {
        var program = ProgramPath;
        var startLine = FindLine(program, "var answer = 42;");
        const string options = "Debugger.AddIn.Options.DebuggingOptionsProvider";
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, startLine);
        try
        {
            async Task<JsonElement> InlineAsync(Func<JsonElement, bool> isReady)
            {
                JsonElement info = default;
                for (int i = 0; i < 40; i++)
                {
                    info = await _app.InvokeAsync("od.debug.inline-info");
                    if (isReady(info))
                        break;
                    await Task.Delay(250);
                }
                return info;
            }
            static string At(JsonElement info, int line) => info.GetProperty("values").EnumerateArray()
                .Where(v => v.GetProperty("line").GetInt32() == line).Select(v => v.GetProperty("text").GetString()).FirstOrDefault();
            static int[] Faded(JsonElement info) => info.GetProperty("faded").EnumerateArray().Select(l => l.GetInt32()).ToArray();

            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            int greeting = FindLine(program, "var greeting =");
            var info = await InlineAsync(i => At(i, greeting) != null);
            Assert.Equal("greeting = \"Hello, Debugger!\"", At(info, greeting));
            // Not assigned yet, and what is after the stop.
            Assert.Null(At(info, startLine));
            Assert.Null(At(info, startLine + 1));
            // What has run is faded in a method without a loop; what comes is not.
            Assert.Contains(greeting, Faded(info));
            Assert.DoesNotContain(startLine, Faded(info));
            Assert.DoesNotContain(FindLine(program, "RunWorkers();"), Faded(info));

            // The step assigned it, which the line and the Locals window mark as a change.
            await _app.InvokeAsync("od.debug.step-over");
            info = await InlineAsync(i => At(i, startLine) != null);
            Assert.Equal("answer = 42", At(info, startLine));
            Assert.True(info.GetProperty("values").EnumerateArray().Single(v => v.GetProperty("line").GetInt32() == startLine).GetProperty("changed").GetBoolean(), info.ToString());
            Assert.False(info.GetProperty("values").EnumerateArray().Single(v => v.GetProperty("line").GetInt32() == greeting).GetProperty("changed").GetBoolean(), info.ToString());
            Assert.Contains(startLine, Faded(info));

            // Each value is in a bubble of its own; the text is legible in both themes, and a change has another colour.
            var theme = (await _app.InvokeAsync("od.workbench.get-theme")).GetProperty("theme").GetString() ?? "Light";
            try
            {
                foreach (var name in new[] { "Dark", "Light" })
                {
                    await _app.InvokeAsync("od.workbench.set-theme", name);
                    info = await _app.InvokeAsync("od.debug.inline-info");
                    var bubbles = info.GetProperty("bubbles").EnumerateArray().ToList();
                    var value = bubbles.Single(b => b.GetProperty("line").GetInt32() == greeting);
                    var change = bubbles.Single(b => b.GetProperty("line").GetInt32() == startLine);
                    Assert.Equal("Value", value.GetProperty("kind").GetString());
                    Assert.Equal("Changed", change.GetProperty("kind").GetString());
                    Assert.NotEqual(value.GetProperty("background").GetString(), change.GetProperty("background").GetString());
                    Assert.All(bubbles, b => Assert.True(Contrast(b.GetProperty("textColor").GetString()!, b.GetProperty("background").GetString()!) >= 4.5, name + ": " + b));
                }
            }
            finally
            {
                await _app.InvokeAsync("od.workbench.set-theme", theme);
            }
            var locals = (await _app.InvokeAsync("od.debug.pad-snapshot", "LocalVarPad")).ToString();
            Assert.Matches("\"Name\":\\s*\"answer\"[^}]*\"HasChanged\":\\s*true", locals);
            Assert.Matches("\"Name\":\\s*\"greeting\"[^}]*\"HasChanged\":\\s*false", locals);

            // Another editor in front, and back.
            await _app.InvokeAsync("od.open-file", _app.DebugTestProjectPath);
            info = await InlineAsync(i => i.GetProperty("values").GetArrayLength() == 0);
            Assert.Equal(0, info.GetProperty("values").GetArrayLength());
            Assert.Empty(Faded(info));
            await _app.InvokeAsync("od.open-file", program);
            info = await InlineAsync(i => At(i, startLine) != null);
            Assert.Equal("answer = 42", At(info, startLine));

            // Turned off in Tools > Options > Debugging, the next stop shows neither.
            var saved = await _app.InvokeAsync("od.options.extension-page-save", options, "showInlineValues", "False");
            Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
            await _app.InvokeAsync("od.options.extension-page-save", options, "fadeCodeThatWillNotRun", "False");
            var stepped = await _app.InvokeAsync("od.debug.step-over");
            int line = stepped.GetProperty("currentLine").GetInt32();
            // The PerfTip comes once the editor shows the new stop, and the values soon after it.
            for (int i = 0; i < 20 && (await _app.InvokeAsync("od.debug.perftip")).GetProperty("line").GetInt32() != line; i++)
                await Task.Delay(250);
            Assert.Equal(line, (await _app.InvokeAsync("od.debug.perftip")).GetProperty("line").GetInt32());
            await Task.Delay(1000);
            info = await _app.InvokeAsync("od.debug.inline-info");
            Assert.Equal(0, info.GetProperty("values").GetArrayLength());
            Assert.Empty(Faded(info));
        }
        finally
        {
            await _app.InvokeAsync("od.options.extension-page-save", options, "showInlineValues", "True");
            await _app.InvokeAsync("od.options.extension-page-save", options, "fadeCodeThatWillNotRun", "True");
            await _app.InvokeAsync("od.debug.stop");
        }
        var after = await _app.InvokeAsync("od.debug.inline-info");
        Assert.Equal(0, after.GetProperty("values").GetArrayLength());
    }

    /// <summary>The contrast ratio of two #AARRGGBB colours as WCAG defines it; 4.5 is enough for text.</summary>
    static double Contrast(string first, string second)
    {
        static double Luminance(string color)
        {
            double Channel(int at)
            {
                double value = Convert.ToInt32(color.Substring(at, 2), 16) / 255.0;
                return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(3) + 0.7152 * Channel(5) + 0.0722 * Channel(7);
        }
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    [Fact]
    public async Task RunToClick_RunsToTheLineUnderTheMouse_AndLeavesNoBreakpoint()
    {
        var program = ProgramPath;
        var startLine = FindLine(program, "var answer = 42;");
        var targetLine = FindLine(program, "Console.WriteLine(numbers.Length);");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, startLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.Equal(startLine, start.GetProperty("currentLine").GetInt32());
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            // Before the debug session ends, so the Debug layout it saves keeps the panes.
            await using var editorArea = await _app.GiveTheEditorTheWindowAsync();

            // No arrow on the line the program is on, nor on a line without code.
            var hover = await _app.InvokeAsync("od.debug.run-to-click", "hover", startLine);
            Assert.False(hover.GetProperty("shown").GetBoolean(), hover.ToString());
            hover = await _app.InvokeAsync("od.debug.run-to-click", "hover", FindLine(program, "// Shows in the Debug output"));
            Assert.False(hover.GetProperty("shown").GetBoolean(), hover.ToString());

            // The mouse over a later line shows the arrow there; pressing it runs the program to that line.
            // The IDE follows the stop a little later than the action reports it.
            await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                hover = await _app.InvokeAsync("od.debug.run-to-click", "hover", targetLine);
                return hover.GetProperty("shown").GetBoolean();
            }, TimeSpan.FromSeconds(10));
            Assert.True(hover.GetProperty("shown").GetBoolean(), hover.ToString() + " " + await _app.InvokeAsync("od.debug.location"));
            Assert.Equal(targetLine, hover.GetProperty("line").GetInt32());
            var pressed = await _app.InvokeAsync("od.debug.run-to-click", "click");
            Assert.True(pressed.GetProperty("success").GetBoolean(), pressed.ToString());
            JsonElement location = default;
            for (int i = 0; i < 60; i++)
            {
                await Task.Delay(500);
                location = await _app.InvokeAsync("od.debug.location");
                if (location.GetProperty("stopped").GetBoolean() && location.GetProperty("currentLine").GetInt32() != startLine)
                    break;
            }
            Assert.Equal(targetLine, location.GetProperty("currentLine").GetInt32());

            // The arrow is gone, and so is the breakpoint that took the program there.
            var state = await _app.InvokeAsync("od.debug.run-to-click");
            Assert.Equal(0, state.GetProperty("line").GetInt32());
            var breakpoints = await _app.InvokeAsync("od.debug.breakpoints");
            Assert.Empty(breakpoints.GetProperty("breakpoints").EnumerateArray());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task DebugLocationLists_ShowTheThreadsAndFrames_AndSwitchTheFrame()
    {
        var program = ProgramPath;
        var stopLine = FindLine(program, "return result;");
        var callLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, stopLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.Equal(stopLine, start.GetProperty("currentLine").GetInt32());

            // Paused in ComputeGreeting: the lists show the program's threads with the current one chosen, and the frames of
            // that thread, innermost first and chosen.
            var bar = await _app.InvokeAsync("od.debug.location-bar");
            Assert.True(bar.GetProperty("found").GetBoolean(), bar.ToString());
            Assert.True(bar.GetProperty("threadsVisible").GetBoolean(), bar.ToString());
            Assert.True(bar.GetProperty("framesVisible").GetBoolean(), bar.ToString());
            Assert.NotEqual(0, bar.GetProperty("selectedThread").GetInt32());
            Assert.Equal(bar.GetProperty("currentThread").GetInt32(), bar.GetProperty("selectedThread").GetInt32());
            var frames = bar.GetProperty("frames").EnumerateArray().Select(f => f.GetString()).ToList();
            Assert.True(frames.Count >= 2, bar.ToString());
            Assert.Contains("ComputeGreeting", frames[0]);
            Assert.Contains("Main", frames[1]);
            Assert.Equal(0, bar.GetProperty("selectedFrame").GetInt32());

            // Choosing the caller's frame shows its line, as a double click in the Call Stack window does.
            bar = await _app.InvokeAsync("od.debug.location-bar", 0, 1);
            Assert.Equal(1, bar.GetProperty("selectedFrame").GetInt32());
            Assert.Equal(callLine, bar.GetProperty("currentLine").GetInt32());

            // While the program runs, neither list is shown.
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            await _app.InvokeAsync("od.debug.continue");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                bar = await _app.InvokeAsync("od.debug.location-bar");
                return !bar.GetProperty("framesVisible").GetBoolean() && !bar.GetProperty("threadsVisible").GetBoolean();
            }, TimeSpan.FromSeconds(15)), bar.ToString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    [Fact]
    public async Task ShowNextStatement_GoesBackToTheStatementTheProgramRunsNext()
    {
        var program = ProgramPath;
        var stopLine = FindLine(program, "return result;");
        var callLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, stopLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.Equal(stopLine, start.GetProperty("currentLine").GetInt32());

            // Look at the caller, as a double click in the Call Stack window does.
            var opened = await _app.InvokeAsync("od.debug.open-frame", "1");
            JsonElement location = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (location = await _app.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32() == callLine,
                TimeSpan.FromSeconds(10)), opened + " " + location);

            var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "Debugger.AddIn.ShowNextStatementCommand");
            Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (location = await _app.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32() == stopLine,
                TimeSpan.FromSeconds(10)), "Show Next Statement did not go back to the stop: " + location);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    [Fact]
    public async Task LocalsSearch_FindsRowsDownToTheSearchDepth()
    {
        var program = ProgramPath;
        var stopLine = FindLine(program, "Console.WriteLine(numbers.Length);");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, stopLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.Equal(stopLine, start.GetProperty("currentLine").GetInt32());

            // A local by its value.
            JsonElement search = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (search = await _app.InvokeAsync("od.debug.variable-search", "locals", "Hello, Debugger")).GetProperty("found").GetBoolean(),
                TimeSpan.FromSeconds(15)), search.ToString());
            Assert.Equal("greeting", search.GetProperty("name").GetString());

            // 11 is an element of numbers: below the first level only.
            search = await _app.InvokeAsync("od.debug.variable-search", "locals", "11", true, 1);
            Assert.False(search.GetProperty("found").GetBoolean(), search.ToString());
            Assert.False(string.IsNullOrEmpty(search.GetProperty("result").GetString()), search.ToString());
            search = await _app.InvokeAsync("od.debug.variable-search", "locals", "11", true, 2);
            Assert.True(search.GetProperty("found").GetBoolean(), search.ToString());
            Assert.Equal("numbers/[1]", search.GetProperty("path").GetString());
            Assert.Equal("11", search.GetProperty("value").GetString());

            // Next goes round to the same row when it is the only match.
            search = await _app.InvokeAsync("od.debug.variable-search", "locals", "11", true, 2);
            Assert.Equal("numbers/[1]", search.GetProperty("path").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    [Fact]
    public async Task StackTraceExplorer_GoesFromAPastedTraceToTheCode()
    {
        var program = ProgramPath;
        var greetingLine = FindLine(program, "return result;");
        var twiceLine = FindLine(program, "static int Twice(int value)");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        var trace = string.Join("\n",
            "System.Exception: boom",
            $"   at DebugTestApp.Program.Main() in {program}:line 10",
            $"   at DebugTestApp.Program.ComputeGreeting(String name) in /build/agent/work/DebugTestApp/Program.cs:line {greetingLine}",
            "   at DebugTestApp.Program.Twice(Int32 value)",
            "   at Nowhere.Missing.Method()");
        var read = await _app.InvokeAsync("od.debug.stack-trace-explorer", trace);
        var lines = read.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(5, lines.Count);
        Assert.False(lines[0].GetProperty("IsFrame").GetBoolean());

        static bool SameFile(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        // Its own file, on this machine.
        var opened = await _app.InvokeAsync("od.debug.stack-trace-explorer", null!, 1);
        Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
        Assert.True(SameFile(program, opened.GetProperty("file").GetString()!), opened.ToString());
        Assert.Equal(10, opened.GetProperty("line").GetInt32());

        // A build server's path: the solution's file of that name.
        opened = await _app.InvokeAsync("od.debug.stack-trace-explorer", null!, 2);
        Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
        Assert.True(SameFile(program, opened.GetProperty("file").GetString()!), opened.ToString());
        Assert.Equal(greetingLine, opened.GetProperty("line").GetInt32());

        // No file: the method the language services find (they may still be loading the solution).
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            (opened = await _app.InvokeAsync("od.debug.stack-trace-explorer", null!, 3)).GetProperty("opened").GetBoolean(),
            TimeSpan.FromSeconds(60)), opened.ToString());
        Assert.True(SameFile(program, opened.GetProperty("file").GetString()!), opened.ToString());
        Assert.Equal(twiceLine, opened.GetProperty("line").GetInt32());

        // Nothing to go to: the window says so.
        opened = await _app.InvokeAsync("od.debug.stack-trace-explorer", null!, 4);
        Assert.False(opened.GetProperty("opened").GetBoolean(), opened.ToString());
        Assert.False(string.IsNullOrEmpty(opened.GetProperty("status").GetString()), opened.ToString());
    }

    [Fact]
    public async Task AutosPad_ShowsTheVariablesOfTheCurrentAndPreviousStatements()
    {
        var program = ProgramPath;
        var callLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, callLine);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            // Stopped on "var message = ComputeGreeting(...)" after "var doubled = numbers.Select(n => { ... }).ToArray();":
            // the names that are variables here, not the method, the lambda's own names or the other locals.
            static string[] Names(JsonElement pad) => pad.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("Name").GetString()!).ToArray();
            var autos = await _app.InvokeAsync("od.debug.pad-snapshot", "AutosPad");
            Assert.True(new[] { "doubled", "numbers", "message" }.SequenceEqual(Names(autos)), autos.ToString());
            Assert.Contains("int[]", autos.GetProperty("items")[1].GetProperty("Type").GetString());

            // After a step, the statement just run and the next one.
            await _app.InvokeAsync("od.debug.step-over");
            autos = await _app.InvokeAsync("od.debug.pad-snapshot", "AutosPad");
            Assert.True(new[] { "message" }.SequenceEqual(Names(autos)), autos.ToString());
            Assert.Equal("\"Hello, World!\"", autos.GetProperty("items")[0].GetProperty("Value").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task StepIntoAndStepOver_UpdateCurrentFrameAndLocals()
    {
        var program = ProgramPath;
        var callLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        var writeLine = FindLine(program, "Console.WriteLine(message);");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, callLine);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            var stepInto = await _app.InvokeAsync("od.debug.step-into", 30);
            Assert.True(stepInto.GetProperty("stopped").GetBoolean(), stepInto.ToString());

            var stackAfterStepInto = await WaitForTopFrameNameAsync("ComputeGreeting", 5);
            var topFrameAfterStepInto = stackAfterStepInto.EnumerateArray().First();
            Assert.Contains("ComputeGreeting", topFrameAfterStepInto.GetProperty("Name").GetString());
            Assert.Contains(stackAfterStepInto.EnumerateArray(), f => f.GetProperty("Name").GetString()!.Contains("Main"));

            var localsInsideMethod = await _app.InvokeAsync("od.debug.locals");
            Assert.Contains(localsInsideMethod.EnumerateArray(), v =>
                v.GetProperty("Name").GetString() == "name"
                && v.GetProperty("Value").GetString()!.Contains("World"));

            var stepOut = await _app.InvokeAsync("od.debug.step-out", 30);
            Assert.True(stepOut.GetProperty("stopped").GetBoolean(), stepOut.ToString());
            Assert.True(stepOut.GetProperty("currentLine").GetInt32() >= callLine);

            var stepOver = await _app.InvokeAsync("od.debug.step-over", 30);
            Assert.True(stepOver.GetProperty("stopped").GetBoolean(), stepOver.ToString());
            var topFrameAfterStepOver = await WaitForTopFrameLineAsync(writeLine, 5);
            Assert.Equal(writeLine, topFrameAfterStepOver.GetProperty("Line").GetInt32());

            var localsAfterStepOver = await _app.InvokeAsync("od.debug.locals");
            Assert.Contains(localsAfterStepOver.EnumerateArray(), v =>
                v.GetProperty("Name").GetString() == "message"
                && v.GetProperty("Value").GetString()!.Contains("Hello, World!"));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    // The IDE's own Build and Debug commands are contributions of its extension API: run them from their menus, and check
    // that the toolbar trades its start buttons for Continue and Break while debugging.
    [Fact]
    public async Task ShellBuildAndDebugMenus_SetTheConfiguration_StepAndStop()
    {
        const string Build = "/SharpDevelop/Workbench/MainMenu/Build", Debug = "/SharpDevelop/Workbench/MainMenu/Debug";
        var program = ProgramPath;
        var callLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        var writeLine = FindLine(program, "Console.WriteLine(message);");
        async Task<string> CheckedConfiguration() => (await _app.InvokeAsync("od.menu.describe-path", Build + "/SetConfiguration")).GetProperty("items")
            .EnumerateArray().Single(i => i.GetProperty("isChecked").GetBoolean()).GetProperty("header").GetString()!;
        async Task<bool> IsOnToolBar(string toolTip) => (await _app.InvokeAsync("od.toolbar.describe-path", "/SharpDevelop/Workbench/ToolBar/Debug")).GetProperty("items")
            .EnumerateArray().Any(i => i.GetProperty("toolTip").GetString()?.StartsWith(toolTip) == true && i.GetProperty("visible").GetBoolean());

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        Assert.Equal("Debug", await CheckedConfiguration());
        Assert.True((await _app.InvokeAsync("od.menu.click-built-item", Build + "/SetConfiguration", "Release")).GetProperty("clicked").GetBoolean());
        await WaitUntilAsync(async () => await CheckedConfiguration() == "Release");
        Assert.True((await _app.InvokeAsync("od.menu.click-built-item", Build + "/SetConfiguration", "Debug")).GetProperty("clicked").GetBoolean());
        await WaitUntilAsync(async () => await CheckedConfiguration() == "Debug");

        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, callLine);
        Assert.False(await IsOnToolBar("Continues the process"));
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.True(await IsOnToolBar("Continues the process"));
            Assert.True(await IsOnToolBar("Break the debugging"));
            Assert.Equal("Disable", (await _app.InvokeAsync("od.menu.invoke-path", Debug, "Run")).GetProperty("failedAction").GetString());

            Assert.True((await _app.InvokeAsync("od.menu.invoke-path", Debug, "Step over")).GetProperty("ran").GetBoolean());
            Assert.Equal(writeLine, (await WaitForTopFrameLineAsync(writeLine, 30)).GetProperty("Line").GetInt32());
            Assert.True((await _app.InvokeAsync("od.menu.invoke-path", Debug, "Stop")).GetProperty("ran").GetBoolean());
            await WaitUntilAsync(async () => !await IsOnToolBar("Continues the process"));
            Assert.Equal("Disable", (await _app.InvokeAsync("od.menu.invoke-path", Debug, "Step out")).GetProperty("failedAction").GetString());

            // Start Without Debugging builds first: its item is disabled until that build ends.
            Assert.True((await _app.InvokeAsync("od.menu.invoke-path", Debug, "RunWithoutDebugger")).GetProperty("ran").GetBoolean());
            await WaitUntilAsync(async () => (await _app.InvokeAsync("od.menu.describe-path", Build)).GetProperty("items").EnumerateArray()
                .First().GetProperty("enabled").GetBoolean());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }

        static async Task WaitUntilAsync(Func<Task<bool>> condition)
        {
            for (var i = 0; i < 100; i++)
            {
                if (await condition())
                    return;
                await Task.Delay(200);
            }
            Assert.Fail("Timed out waiting for the IDE.");
        }
    }

    [Fact]
    public async Task ContinueDebug_HitsSecondBreakpoint()
    {
        var program = ProgramPath;
        var firstLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        var secondLine = FindLine(program, "Console.WriteLine(message);");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, firstLine);
        await _app.InvokeAsync("od.debug.set-breakpoint", program, secondLine);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.Equal(firstLine, start.GetProperty("currentLine").GetInt32());

            var cont = await _app.InvokeAsync("od.debug.continue", true, 30);
            Assert.True(cont.GetProperty("stopped").GetBoolean(), cont.ToString());
            Assert.Equal(secondLine, cont.GetProperty("currentLine").GetInt32());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    /// <summary>Only the bookmark manager is told here, as by the Breakpoints window and by deleting a breakpoint's line.</summary>
    [Fact]
    public async Task RemovingBreakpointsWhileStopped_LetsTheProgramRunPastThem()
    {
        var program = ProgramPath;
        var firstLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        var secondLine = FindLine(program, "Console.WriteLine(message);");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, firstLine);
        await _app.InvokeAsync("od.debug.set-breakpoint", program, secondLine);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.Equal(firstLine, start.GetProperty("currentLine").GetInt32());

            await _app.InvokeAsync("od.debug.clear-breakpoints");
            var cont = await _app.InvokeAsync("od.debug.continue", true, 10);
            Assert.False(cont.GetProperty("stopped").GetBoolean(), cont.ToString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task DebugStart_SwitchesToDebugLayout_AndStopRestoresDefault_KeepingPadsOpen()
    {
        // Regression coverage for the debug-session layout switching (doc/technotes/ilspy.md
        // "Legacy pad migration", 2026-08-09):
        //  - BaseDebuggerService.OnDebugStarting switches the workbench to the "Debug" layout,
        //    and that switch must NOT evict pads the user had open (the incremental layout
        //    contract - previously the Debug layout switch *closed* ErrorList & co).
        //  - WindowsDebugger.Stop() used to skip SessionExited entirely for an explicit stop
        //    (DapSession.CleanupSession never raises Exited), so OnDebugStopped never ran and the
        //    workbench stayed on "Debug" forever - the fix calls SessionExited() after
        //    CurrentSession.Stop(), which must switch the layout back to "Default".
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            // While stopped at the breakpoint, the debugger's automatic layout switch is active:
            var layoutDuring = await _app.InvokeAsync("od.layout.current-name");
            Assert.Equal("Debug", layoutDuring.GetProperty("layoutName").GetString());

            // ...and the pads that were open before the session started must still be docked.
            var during = await _app.InvokeAsync("od.layout.tool-panes");
            var visibleDuring = VisibleContentIds(during).ToHashSet();
            Assert.Contains("ProjectBrowser", visibleDuring);
            Assert.Contains("OutputPad", visibleDuring);
            Assert.Contains("ErrorList", visibleDuring);

            await _app.InvokeAsync("od.debug.stop");

            // The explicit-stop fix: the layout must switch back to Default on its own.
            var layoutAfter = await _app.InvokeAsync("od.layout.current-name");
            Assert.Equal("Default", layoutAfter.GetProperty("layoutName").GetString());

            var after = await _app.InvokeAsync("od.layout.tool-panes");
            var visibleAfter = VisibleContentIds(after).ToHashSet();
            Assert.Contains("ProjectBrowser", visibleAfter);
            Assert.Contains("OutputPad", visibleAfter);
            Assert.Contains("ErrorList", visibleAfter);

            var info = await _app.InvokeAsync("od.debug.service-info");
            Assert.False(info.GetProperty("isDebugging").GetBoolean());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    static IEnumerable<string> VisibleContentIds(JsonElement toolPanes)
        => toolPanes.GetProperty("panes").EnumerateArray()
            .Where(p => p.GetProperty("IsVisible").GetBoolean())
            .Select(p => p.GetProperty("ContentId").GetString()!);

    [Fact]
    public async Task DebugStart_WhenTargetMissing_FailsCleanlyInsteadOfHanging()
    {
        // Regression coverage for the premature-exit/adapter-failure bug: WindowsDebugger.StartAsync
        // used to leave the paused-line marker in place and the toolbar in a "still debugging"-looking
        // state if the session died right after starting (e.g. SharpDbg's CommandUnknownException
        // when handed an apphost path, or the debuggee's target framework being missing). We can't
        // easily force those exact OS/runtime-specific failures on demand, but WindowsDebugger.StartAsync
        // takes the same catch-block path (clear marker, print "ERROR: ...", activate the Debug output
        // channel, stop) whenever the debug target can't be launched at all - so making the target
        // executable briefly disappear exercises that same code path deterministically.
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);

        string outputDir = Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "bin", "Debug", "net10.0");
        var moved = new List<(string From, string To)>();
        foreach (string file in Directory.GetFiles(outputDir, "DebugTestApp.*"))
        {
            string away = file + ".movedfortest";
            File.Move(file, away);
            moved.Add((file, away));
        }

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 20);

            // Must return promptly reporting failure - not hang, not report a phantom "still debugging".
            Assert.False(start.GetProperty("started").GetBoolean(), start.ToString());
            Assert.False(start.GetProperty("isDebugging").GetBoolean(), start.ToString());

            var info = await _app.InvokeAsync("od.debug.service-info");
            Assert.False(info.GetProperty("isDebugging").GetBoolean());
            Assert.False(info.GetProperty("isProcessRunning").GetBoolean());

            var output = await _app.InvokeAsync("od.debug.output");
            Assert.Contains("ERROR", output.GetProperty("text").GetString());
        }
        finally
        {
            foreach (var (from, to) in moved)
                File.Move(to, from);
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    string ProgramPath => Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "Program.cs");

    static int FindLine(string path, string marker)
    {
        var lines = File.ReadAllLines(path);
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(marker, StringComparison.Ordinal))
                return i + 1;
        }
        throw new InvalidOperationException($"Marker '{marker}' not found in {path}.");
    }

    static string Normalize(string? path) => (path ?? string.Empty).Replace('\\', '/');

    async Task<JsonElement> WaitForTopFrameLineAsync(int expectedLine, int timeoutSeconds)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
        JsonElement result = default;
        while (DateTime.UtcNow < deadline)
        {
            var stack = await _app.InvokeAsync("od.debug.call-stack");
            // Empty while the debuggee runs, as during a step started from the menu.
            if (stack.GetArrayLength() > 0)
            {
                result = stack.EnumerateArray().First();
                if (result.GetProperty("Line").GetInt32() == expectedLine)
                    break;
            }
            await Task.Delay(100);
        }
        return result;
    }

    async Task<JsonElement> WaitForTopFrameNameAsync(string expectedName, int timeoutSeconds)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
        JsonElement result = default;
        while (DateTime.UtcNow < deadline)
        {
            result = await _app.InvokeAsync("od.debug.call-stack");
            var frames = result.EnumerateArray().ToArray();
            if (frames.Length > 0 && frames[0].GetProperty("Name").GetString()!.Contains(expectedName))
                break;
            await Task.Delay(100);
        }
        return result;
    }
}
