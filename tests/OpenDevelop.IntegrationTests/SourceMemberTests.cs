using System.Text.Json;

using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>The types and members below the C# files of a project in the Projects pad.</summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class SourceMemberTests(OpenDevelopAppFixture app)
{
    const string Customer = """
        namespace MyApp.Models;

        public class Customer
        {
            private int id;
            public string Name { get; set; } = "";
            public void Save() { }
        #if NET10_0_OR_GREATER && DEBUG
            private bool Validate() => id > 0;
        #else
            private bool Old() => false;
        #endif
        }
        """;

    [Fact]
    public Task AFile_ExpandsToItsTypes_AndFollowsTheEditor() => WithProjectAsync(async folder =>
    {
        // A double click on a file with nothing but types only opens it, as before.
        var clicked = await app.InvokeAsync("od.project-browser.double-click", "File", "Order.cs");
        Assert.True(clicked.GetProperty("success").GetBoolean(), clicked.ToString());
        JsonElement caret = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (caret = await app.InvokeAsync("od.editor.caret")).GetProperty("file").GetString()!.EndsWith("Order.cs", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), caret.ToString());
        Assert.False((await app.InvokeAsync("od.project-browser.node", "File", "Order.cs")).GetProperty("isExpanded").GetBoolean());

        // The nested file first, then the types. Nothing is read before.
        string[] before = await ChildrenAsync("File", "Customer.cs");
        Assert.Equal(2, before.Length);
        Assert.Equal("Customer.Designer.cs", before[0]);
        Assert.NotEqual("Customer", before[1]);
        await ExpandAsync("File", "Customer.cs");
        await WaitForChildrenAsync("File", "Customer.cs", "Customer.Designer.cs", "Customer");
        await ExpandAsync("SourceMember", "Customer");
        await WaitForChildrenAsync("SourceMember", "Customer", "id : int", "Name : string", "Save() : void", "Validate() : bool");
        var type = await app.InvokeAsync("od.project-browser.node", "SourceMember", "Customer");
        Assert.False(type.GetProperty("isReadOnly").GetBoolean(), type.ToString());
        // Neither renamed nor deleted here.
        Assert.False((await app.InvokeAsync("od.project-browser.context-menu", "SourceMember", "Customer")).ToString().Contains("Rename", StringComparison.Ordinal));

        // A double click opens the file at the member.
        clicked = await app.InvokeAsync("od.project-browser.double-click", "SourceMember", "Save() : void");
        Assert.True(clicked.GetProperty("success").GetBoolean(), clicked.ToString());
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (caret = await app.InvokeAsync("od.editor.caret")).GetProperty("line").GetInt32() == 7, TimeSpan.FromSeconds(30)), caret.ToString());
        Assert.EndsWith("Customer.cs", caret.GetProperty("file").GetString());

        // What is typed is shown before it is saved, and the type stays expanded. Not only by the parse that opening the file started.
        await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await app.InvokeAsync("od.editor.type-text", "Re");
        await WaitForChildrenAsync("SourceMember", "Customer", "id : int", "Name : string", "ReSave() : void", "Validate() : bool");
        Assert.DoesNotContain("ReSave", await File.ReadAllTextAsync(Path.Combine(folder, "Customer.cs"), TestContext.Current.CancellationToken));
    });

    async Task<string[]> ChildrenAsync(string kind, string name)
    {
        var node = await app.InvokeAsync("od.project-browser.node", kind, name);
        return node.GetProperty("found").GetBoolean() ? [.. node.GetProperty("childNames").EnumerateArray().Select(child => child.GetString()!)] : ["not found"];
    }

    async Task WaitForChildrenAsync(string kind, string name, params string[] expected)
    {
        string[] children = [];
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (children = await ChildrenAsync(kind, name)).SequenceEqual(expected), TimeSpan.FromSeconds(30)),
            $"{name}: {string.Join(", ", children)}, not {string.Join(", ", expected)}");
    }

    async Task ExpandAsync(string kind, string? name)
        => Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await app.InvokeAsync("od.project-browser.select", kind, name, true)).GetProperty("success").GetBoolean(), TimeSpan.FromSeconds(30)), "No node " + name);

    async Task WithProjectAsync(Func<string, Task> test)
    {
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "od-members-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "MyApp.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><Compile Update="Customer.Designer.cs"><DependentUpon>Customer.cs</DependentUpon></Compile></ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(folder, "Customer.cs"), Customer);
            File.WriteAllText(Path.Combine(folder, "Customer.Designer.cs"), "partial class Designer { }");
            File.WriteAllText(Path.Combine(folder, "Order.cs"), "class Order { }");
            File.WriteAllText(Path.Combine(folder, "MyApp.slnx"), "<Solution>\n  <Project Path=\"MyApp.csproj\" />\n</Solution>\n");
            await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Services.ProjectBrowserPad");
            Assert.True((await app.InvokeAsync("od.open-solution", Path.Combine(folder, "MyApp.slnx"))).GetProperty("success").GetBoolean());
            await ExpandAsync("Solution", null);
            await ExpandAsync("Project", "MyApp");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await app.InvokeAsync("od.project-browser.select", "File", "Order.cs")).GetProperty("success").GetBoolean(), TimeSpan.FromSeconds(30)), "The project is not shown");
            await test(folder);
        }
        finally
        {
            await app.InvokeAsync("od.close-all-document-views");
            await app.InvokeAsync("od.close-solution");
            Directory.Delete(folder, true);
        }
    }
}
