using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Resources;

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
        }
        var folder = Directory.CreateTempSubdirectory("od-content-").FullName;
        string? name = null;
        try
        {
            var assembly = WriteAssembly(folder, "OdResources", _ => { }, ("Strings.resources", strings.ToArray()), ("Dot.ico", Icon()), ("Data.bin", [0, 1, 0xFF, 0xFE, 2]));
            name = await OpenAsync(assembly);
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", "Resources", expand: true), TimeSpan.FromSeconds(60)), "No Resources node");

            foreach (var (node, content) in new (string, string[])[] {
                ("Strings.resources", ["ResourceStringTable", "Hello from the string table", "ResourceObjectTable", "4711"]),
                ("Dot.ico", ["1x1, 32 bit"]),
                // Its Save button is an element of the text, so it shows only in ILSpy's own view.
                ("Data.bin", ["Data.bin (Embedded"]),
            })
            {
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", node, expand: false), TimeSpan.FromSeconds(10)), $"No node {node}");
                var opened = await app.InvokeAsync("od.project-browser.open-selected");
                Assert.Equal("DecompiledCodeViewContent", opened.GetProperty("activeView").GetString());
                var shown = "";
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                {
                    shown = (await app.InvokeAsync("od.ilspy.status")).ToString() + (await app.GetUITreeAsync()).ToString();
                    return content.All(shown.Contains);
                }, TimeSpan.FromSeconds(15)), $"{node}: {string.Join(", ", content.Where(c => !shown.Contains(c)))} is not shown");
            }
        }
        finally
        {
            if (name != null)
                await app.InvokeAsync("od.assembly-project.close", name);
            Directory.Delete(folder, recursive: true);
        }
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
