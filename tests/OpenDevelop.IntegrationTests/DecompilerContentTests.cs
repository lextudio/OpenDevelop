using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Resources;
using System.Runtime.Loader;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>What ILSpy's nodes and commands show of assemblies that these tests make themselves.</summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class DecompilerContentTests(OpenDevelopAppFixture app)
{
    [Fact]
    public async Task ResourcesOfAnOpenAssembly_ShowTheirContent()
    {
        var strings = new MemoryStream();
        using (var writer = new ResourceWriter(strings))
        {
            writer.AddResource("Greeting", "Hello from the string table");
            writer.AddResource("Count", 4711);
            // An image list of 32 bit, as Visual Studio wrote it on Windows, and a damaged one.
            var list = Convert.FromBase64String(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ImageStream32.txt")));
            const string streamer = "System.Windows.Forms.ImageListStreamer, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";
            writer.AddResourceData("Icons.ImageStream", streamer, list);
            writer.AddResourceData("Damaged.ImageStream", streamer, list[..1000]);
        }
        var folder = Directory.CreateTempSubdirectory("od-content-").FullName;
        string? name = null;
        try
        {
            var assembly = WriteAssembly(folder, "OdResources", _ => { }, ("Strings.resources", strings.ToArray()), ("Dot.ico", Icon()), ("Data.bin", [0, 1, 0xFF, 0xFE, 2]));
            name = await OpenAsync(assembly);
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", "Resources", expand: true), TimeSpan.FromSeconds(60)), "No Resources node");

            foreach (var (node, content) in new (string, string[])[] {
                ("Strings.resources", ["ResourceStringTable", "Hello from the string table", "ResourceObjectTable", "4711", "Damaged.ImageStream"]),
                ("Dot.ico", ["1x1, 32 bit"]),
                // Its Save button is an element of the text, so it shows only in ILSpy's own view.
                ("Data.bin", ["Data.bin (Embedded"]),
                // Last: once the code editor has shown a node, od.ilspy.status prefers its text.
                ("Icons.ImageStream", ["Icons.ImageStream = System.Windows.Forms.ImageListStreamer, images: 3"]),
            })
            {
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", node, expand: node is "Strings.resources" or "Icons.ImageStream"), TimeSpan.FromSeconds(10)), $"No node {node}");
                var opened = await app.InvokeAsync("od.project-browser.open-selected");
                // Plain text is shown in the code editor, everything else in ILSpy's own view.
                Assert.Equal(node == "Icons.ImageStream" ? "DecompiledSelectionViewContent" : "DecompiledCodeViewContent", opened.GetProperty("activeView").GetString());
                var shown = "";
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                {
                    shown = (await app.InvokeAsync("od.ilspy.status")).ToString() + (await app.GetUITreeAsync()).ToString();
                    return content.All(shown.Contains);
                }, TimeSpan.FromSeconds(15)), $"{node}: {string.Join(", ", content.Where(c => !shown.Contains(c)))} is not shown");
            }

            // The pictures of the list are nodes of their own.
            Assert.True((await SelectAsync("ReadOnlyNode", "Image2.png", expand: false)), "No node Image2.png");
            await app.InvokeAsync("od.project-browser.open-selected");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await ElementsInAsync("DecompilerTextView")).Any(e =>
                e.GetProperty("type").GetString() == "Image" && e.TryGetProperty("bounds", out var bounds) && bounds.ValueKind == JsonValueKind.Object
                && (bounds.GetProperty("width").GetDouble(), bounds.GetProperty("height").GetDouble()) == (16, 16)), TimeSpan.FromSeconds(15)), "No picture of 16 x 16");
        }
        finally
        {
            if (name != null)
                await app.InvokeAsync("od.assembly-project.close", name);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task SeveralResources_ShowTheirTextInOneDocument()
    {
        var folder = Directory.CreateTempSubdirectory("od-content-").FullName;
        string? name = null;
        try
        {
            name = await OpenAsync(WriteAssembly(folder, "OdTexts", _ => { }, ("One.txt", "The first text"u8.ToArray()), ("Two.xml", "<second />"u8.ToArray()), ("Data.bin", [0, 1, 0xFF, 0xFE, 2])));
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", "Resources", expand: true), TimeSpan.FromSeconds(60)), "No Resources node");
            await app.InvokeAsync("od.project-browser.click", "ReadOnlyNode", "One.txt");
            await app.InvokeAsync("od.project-browser.click", "ReadOnlyNode", "Two.xml", "Control");
            await app.InvokeAsync("od.project-browser.click", "ReadOnlyNode", "Data.bin", "Control");
            var menu = await app.InvokeAsync("od.project-browser.right-click", "ReadOnlyNode", "One.txt", "Decompile to new tab");
            Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());

            // Each with its line of description; a binary one has nothing else.
            string[] content = ["// One.txt (Embedded", "The first text", "// Two.xml = ", "<second />", "// Data.bin (Embedded"];
            var shown = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                shown = (await app.InvokeAsync("od.ilspy.status")).GetProperty("decompiledTextSnippet").GetString() ?? "";
                return content.All(shown.Contains);
            }, TimeSpan.FromSeconds(20)), shown);
            Assert.DoesNotContain('\u0001', shown);
        }
        finally
        {
            if (name != null)
                await app.InvokeAsync("od.assembly-project.close", name);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task BamlOfAnOpenAssembly_IsShownAsXaml()
    {
        var folder = Directory.CreateTempSubdirectory("od-content-").FullName;
        var fixture = LocateBamlFixture();
        var bytes = File.ReadAllBytes(fixture);
        var application = bytes.AsSpan().IndexOf("BamlFixture.App"u8);
        Assert.True(application > 0, "No BAML of the application");
        var signature = Encoding.Unicode.GetBytes("MSBAML");
        bytes.AsSpan(bytes.AsSpan(0, application).LastIndexOf(signature), signature.Length).Fill(0xFF);
        var damaged = Path.Combine(folder, "BamlFixture.dll");
        File.WriteAllBytes(damaged, bytes);
        string? name = null;
        try
        {
            foreach (var (assembly, node, content) in new (string, string, string[])[] {
                (damaged, "app.baml", ["Exception"]),
                // Where it was built: the names of the handlers need WPF, which is beside it.
                (fixture, "mainwindow.baml", ["<Window x:Class=\"BamlFixture.MainWindow\"", "Click=\"OnGreet\"", "{StaticResource AccentBrush}"]),
            })
            {
                name = await OpenAsync(assembly);
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", "Resources", expand: true), TimeSpan.FromSeconds(60)), "No Resources node");
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", "BamlFixture.g.resources", expand: true), TimeSpan.FromSeconds(10)), "No node of the resources");
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", node, expand: false), TimeSpan.FromSeconds(10)), $"No node {node}");
                var opened = await app.InvokeAsync("od.project-browser.open-selected");
                // ILSpy's own view of text, which is read only; not the XAML designer.
                Assert.Equal("DecompiledCodeViewContent", opened.GetProperty("activeView").GetString());
                var shown = "";
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                {
                    shown = (await app.InvokeAsync("od.ilspy.status")).GetProperty("decompiledTextSnippet").GetString() ?? "";
                    return content.All(shown.Contains);
                }, TimeSpan.FromSeconds(30)), $"{node}: {shown}");
                await app.InvokeAsync("od.assembly-project.close", name);
                name = null;
            }
        }
        finally
        {
            if (name != null)
                await app.InvokeAsync("od.assembly-project.close", name);
            Directory.Delete(folder, recursive: true);
        }
    }

    static string LocateBamlFixture()
    {
        for (var directory = AppContext.BaseDirectory; directory != null; directory = Path.GetDirectoryName(directory))
            if (Path.Combine(directory, "tests", "fixtures", "BamlFixture") is var fixture && Directory.Exists(fixture))
                return Directory.GetFiles(Path.Combine(fixture, "bin"), "BamlFixture.dll", SearchOption.AllDirectories).MaxBy(File.GetLastWriteTimeUtc)
                    ?? throw new FileNotFoundException("The fixture BamlFixture is not built");
        throw new DirectoryNotFoundException("tests/fixtures/BamlFixture");
    }

    [Fact]
    public async Task OneAssembly_IsReadAgain()
    {
        var folder = Directory.CreateTempSubdirectory("od-content-").FullName;
        string? name = null;
        try
        {
            name = await OpenAsync(WriteAssembly(folder, "OdReload", module => AddType(module, "Before", "Field")));
            WriteAssembly(folder, "OdReload", module => AddType(module, "After", "Field"));
            var chosen = await app.InvokeAsync("od.project-browser.invoke-context-menu", "ReadOnlyProject", "OpenDevelop.AssemblyProjects.ReloadAssemblyCommand", name);
            Assert.True(chosen.GetProperty("started").GetBoolean(), chosen.ToString());
            var status = default(JsonElement);
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                status = await app.InvokeAsync("od.assembly-project.status");
                var open = status.GetProperty("assemblies").EnumerateArray().Single(a => a.GetProperty("name").GetString() == name);
                return Directory.GetFiles(open.GetProperty("folder").GetString()!, "After.cs", SearchOption.AllDirectories).Length == 1;
            }, TimeSpan.FromSeconds(60)), status.ToString());
        }
        finally
        {
            if (name != null)
                await app.InvokeAsync("od.assembly-project.close", name);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task TwoAssemblies_AreCompared()
    {
        var folder = Directory.CreateTempSubdirectory("od-content-").FullName;
        string? name = null;
        try
        {
            var left = WriteAssembly(folder, "OdCompareLeft", module =>
            {
                AddType(module, "Same", "Stays");
                AddType(module, "Changed", "Stays", "OnlyLeft");
                AddType(module, "Removed", "Gone");
            });
            var right = WriteAssembly(folder, "OdCompareRight", module =>
            {
                AddType(module, "Same", "Stays");
                AddType(module, "Changed", "Stays", "OnlyRight");
                AddType(module, "Added", "New");
            });
            name = await OpenAsync(left);
            var menu = (await app.InvokeAsync("od.project-browser.context-menu", "ReadOnlyProject", name)).ToString();
            Assert.Contains("Compare With...", menu);

            await app.InvokeAsync("od.assembly-project.compare", left, right);
            Assert.Matches(@"OdCompareLeft, .* -> OdCompareRight, ", await RowsAsync("OdCompareLeft"));

            // The buttons are: swap, expand all, copy.
            await TapAsync("Button", 1);
            var rows = await RowsAsync("OnlyRight");
            Assert.All(["Changed", "Removed", "Added", "OnlyLeft"], text => Assert.Contains(text, rows));
            Assert.DoesNotContain("Stays", rows);
            Assert.DoesNotContain("Same", rows);

            // The tool bar's own overflow button is the first.
            await TapAsync("ToggleButton", 1);
            await RowsAsync("Same");

            await TapAsync("Button", 0);
            Assert.Matches("OdCompareRight, .* -> OdCompareLeft, ", await RowsAsync("-> OdCompareLeft"));
        }
        finally
        {
            if (name != null)
                await app.InvokeAsync("od.assembly-project.close", name);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task ResultsOfTheSearch_OpenInTheProject_AndResourcesInADocument()
    {
        var folder = Directory.CreateTempSubdirectory("od-content-").FullName;
        string? name = null;
        try
        {
            var assembly = WriteAssembly(folder, "OdSearched", module => AddType(module, "Wanted", "Before", "OdReached"), ("Found.txt", "The text of the resource"u8.ToArray()));
            name = await OpenAsync(assembly);

            for (int time = 0; time < 2; time++) // again when the node is selected already and its document is behind another one
            {
                // A name of its own: decompiling BAML adds the assemblies of the framework to the list that is searched.
                await ActivateAsync("OdReached");
                JsonElement view = default;
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                {
                    view = await app.InvokeAsync("od.active-view");
                    return view.TryGetProperty("fileName", out var file) && file.GetString() is { } path && Path.GetFileName(path) == "Wanted.cs" && !path.StartsWith("ilspy:", StringComparison.Ordinal)
                        && view.GetProperty("caretLineText").GetString()!.Contains("OdReached");
                }, TimeSpan.FromSeconds(30)), "Wanted.cs is not shown: " + view);

                await ActivateAsync("r:Found.txt");
                var status = "";
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                {
                    status = (await app.InvokeAsync("od.ilspy.status")).GetProperty("selectedNodeDetails").ToString();
                    var shown = (await app.InvokeAsync("od.active-view")).ToString();
                    return status.Contains("Found.txt") && !shown.Contains("Wanted.cs");
                }, TimeSpan.FromSeconds(30)), "The resource is not selected and shown: " + status);
            }
        }
        finally
        {
            await app.InvokeAsync("od.ilspy.search", ""); // the term would stay for the next test
            if (name != null)
                await app.InvokeAsync("od.assembly-project.close", name);
            Directory.Delete(folder, recursive: true);
        }

        async Task ActivateAsync(string term)
        {
            JsonElement found = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                found = await app.InvokeAsync("od.ilspy.search", term);
                return found.GetProperty("success").GetBoolean() && found.GetProperty("count").GetInt32() > 0;
            }, TimeSpan.FromSeconds(30)), found.ToString());
            var activated = await app.InvokeAsync("od.ilspy.search-activate", 0);
            Assert.True(activated.GetProperty("success").GetBoolean(), activated.ToString());
        }
    }

    [Fact]
    public async Task OptionsOfTheDecompiler_HoldForILSpysDocumentsToo()
    {
        const string page = "OpenDevelop.AssemblyProjects.DecompilerOptionsPage";
        var assembly = Path.Combine(Path.GetDirectoryName(app.DebugTestProjectPath)!, "bin", "Debug", "net10.0", "DebugTestApp.dll");
        Assert.True((await app.InvokeAsync("od.ilspy.open-assembly", assembly)).GetProperty("opened").GetBoolean());
        Assert.Contains("using System;", await DecompileAsync());
        try
        {
            var saved = await app.InvokeAsync("od.options.extension-page-save", page, "usingDeclarations", "False");
            Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
            var text = await DecompileAsync();
            Assert.DoesNotContain("using System;", text);
            Assert.Contains("System.Linq.Enumerable", text);

            // The document itself passes ILSpy's settings on.
            await app.InvokeAsync("od.ilspy.navigate-to-type", "DebugTestApp", "DebugTestApp.Program");
            JsonElement view = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                view = await app.InvokeAsync("od.active-view");
                return view.TryGetProperty("textPreview", out var preview) && preview.GetString() is { } shown && shown.Contains("namespace DebugTestApp") && !shown.Contains("using System;");
            }, TimeSpan.FromSeconds(30)), "The document has other settings: " + view);
        }
        finally
        {
            await app.InvokeAsync("od.options.extension-page-save", page, "usingDeclarations", "True");
        }

        async Task<string> DecompileAsync()
        {
            var type = await app.InvokeAsync("od.ilspy.decompile-type", "DebugTestApp", "DebugTestApp.Program");
            Assert.True(type.GetProperty("success").GetBoolean(), type.ToString());
            return type.GetProperty("outputSnippet").GetString()!;
        }
    }

    [Fact]
    public async Task AttributesOfAnAssemblyInAProgram_ShowValuesOfTypesInItsReferences()
    {
        var folder = Directory.CreateTempSubdirectory("od-content-").FullName;
        try
        {
            // An enum's size is known only from the assembly that defines it: here one of .NET, which is not in the program and which no other test needs.
            var marks = WriteAssembly(folder, "OdMarks", module =>
            {
                var mark = module.DefineType("Sample.MarkAttribute", TypeAttributes.Public, typeof(Attribute));
                var il = mark.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(System.Net.Mail.MailPriority)]).GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, typeof(Attribute).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, [])!);
                il.Emit(OpCodes.Ret);
                mark.CreateType();
            });
            var context = new AssemblyLoadContext(null, isCollectible: true);
            var assembly = WriteAssembly(folder, "OdMarked", module =>
            {
                using var file = new MemoryStream(File.ReadAllBytes(marks));
                var mark = context.LoadFromStream(file).GetType("Sample.MarkAttribute", throwOnError: true)!;
                var marked = (AssemblyBuilder)module.Assembly;
                marked.SetCustomAttribute(mark.GetConstructors()[0], [1, 0, /* MailPriority.High */ 2, 0, 0, 0, 0, 0]);
                marked.SetCustomAttribute(new CustomAttributeBuilder(typeof(TargetFrameworkAttribute).GetConstructor([typeof(string)])!, [$".NETCoreApp,Version=v{Environment.Version.Major}.0"]));
            });
            context.Unload();
            // An assembly with a file of its own is shown by its project, which loads the references anyway.
            var program = Path.Combine(folder, "OdMarkedProgram.exe");
            SingleFileBundleWriter.Write(program, (File.ReadAllBytes(assembly), 1, "OdMarked.dll"), (File.ReadAllBytes(marks), 1, "OdMarks.dll"));
            await app.InvokeAsync("od.open-file", program);
            JsonElement node = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyProject", "OdMarkedProgram.exe", expand: true), TimeSpan.FromSeconds(30)), "The program did not open");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (node = await app.InvokeAsync("od.project-browser.node", "ReadOnlyNode", "OdMarked")).GetProperty("found").GetBoolean(), TimeSpan.FromSeconds(30)), "No OdMarked node");
            Assert.True(await SelectAsync("ReadOnlyNode", node.GetProperty("name").GetString()!, expand: false), node.ToString());
            await app.InvokeAsync("od.project-browser.open-selected");
            var shown = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (shown = (await app.InvokeAsync("od.ilspy.status")).ToString()).Contains("[assembly: Mark(MailPriority.High)]"), TimeSpan.FromSeconds(30)), shown);
        }
        finally
        {
            await app.InvokeAsync("od.project-browser.invoke-context-menu", "ReadOnlyProject", "OpenDevelop.AssemblyProjects.CloseAssemblyCommand", "OdMarkedProgram.exe");
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The texts in the comparison, a line each, once <paramref name="expected"/> is among them.</summary>
    async Task<string> RowsAsync(string expected)
    {
        var rows = "";
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            rows = string.Join("\n", (await ElementsInAsync("CompareView")).Select(e => e.TryGetProperty("text", out var text) ? text.ToString() : "").Where(t => t.Length > 0));
            return rows.Contains(expected);
        }, TimeSpan.FromSeconds(30)), $"No {expected} in: {rows}");
        return rows;
    }

    async Task TapAsync(string type, int index)
        => await app.TapAsync((await ElementsInAsync("CompareView")).Where(e => e.GetProperty("type").GetString() == type).ElementAt(index).GetProperty("id").GetString()!);

    async Task<JsonElement[]> ElementsInAsync(string container)
    {
        return [.. Below((await app.GetUITreeAsync()).GetProperty("elements")).Where(e => e.TryGetProperty("type", out var type) && type.GetString() == container).Take(1).SelectMany(Below)];

        static IEnumerable<JsonElement> Below(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.Array => element.EnumerateArray().SelectMany(Below),
            JsonValueKind.Object => (element.TryGetProperty("children", out var children) ? Below(children) : []).Prepend(element),
            _ => [],
        };
    }

    static void AddType(ModuleBuilder module, string name, params string[] fields)
    {
        var type = module.DefineType("Sample." + name, TypeAttributes.Public);
        foreach (var field in fields)
            type.DefineField(field, typeof(int), FieldAttributes.Public);
        type.CreateType();
    }

    /// <summary>Opens an assembly in the Projects pad and expands it there; returns the name of its project.</summary>
    async Task<string> OpenAsync(string assembly)
    {
        await app.InvokeAsync("od.open-file", assembly);
        string? name = null;
        var status = "";
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            var answer = await app.InvokeAsync("od.assembly-project.status");
            status = answer.ToString();
            name = answer.GetProperty("assemblies").EnumerateArray().Select(a => a.GetProperty("name").GetString())
                .FirstOrDefault(n => n!.StartsWith(Path.GetFileNameWithoutExtension(assembly), StringComparison.Ordinal));
            return name != null && await SelectAsync("ReadOnlyProject", name, expand: true);
        }, TimeSpan.FromSeconds(60)), status);
        return name!;
    }

    async Task<bool> SelectAsync(string kind, string name, bool expand)
        => (await app.InvokeAsync("od.project-browser.select", kind, name, expand)).GetProperty("success").GetBoolean();

    static string WriteAssembly(string folder, string name, Action<ModuleBuilder> addTypes, params (string Name, byte[] Data)[] resources)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(name) { Version = new Version(1, 0) }, typeof(object).Assembly);
        addTypes(assembly.DefineDynamicModule(name));
        var metadata = assembly.GenerateMetadata(out var il, out _);
        var data = new BlobBuilder();
        foreach (var resource in resources)
        {
            data.Align(8);
            metadata.AddManifestResource(ManifestResourceAttributes.Public, metadata.GetOrAddString(resource.Name), default, (uint)data.Count);
            data.WriteInt32(resource.Data.Length);
            data.WriteBytes(resource.Data);
        }
        var file = new BlobBuilder();
        new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.Dll | Characteristics.ExecutableImage),
            new MetadataRootBuilder(metadata), il, managedResources: data).Serialize(file);
        var path = Path.Combine(folder, name + ".dll");
        File.WriteAllBytes(path, file.ToArray());
        return path;
    }

    /// <summary>One red pixel.</summary>
    static byte[] Icon()
    {
        var icon = new BlobBuilder();
        icon.WriteBytes((byte[])[0, 0, 1, 0, 1, 0, /* 1x1 */ 1, 1, 0, 0, 1, 0, 32, 0]);
        icon.WriteInt32(48); // the image: header, pixel, mask
        icon.WriteInt32(22);
        icon.WriteInt32(40);
        icon.WriteInt32(1);
        icon.WriteInt32(2); // the height counts the mask too
        icon.WriteBytes((byte[])[1, 0, 32, 0]);
        icon.WriteBytes(0, 24);
        icon.WriteBytes((byte[])[0, 0, 255, 255, 0, 0, 0, 0]);
        return icon.ToArray();
    }
}
