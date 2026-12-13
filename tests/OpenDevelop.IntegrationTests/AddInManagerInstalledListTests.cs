using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The AddIn Manager's Installed list in a real IDE. The add-ins the application ships (the Git add-in
/// among them) are preinstalled and offer no Uninstall, whether or not their manifest says so; an add-in in
/// the user add-in directory — where an installed .odaddin ends up — is user-installed and stays uninstallable.
/// </summary>
public class AddInManagerInstalledListTests
{
    const string Git = "ICSharpCode.GitAddIn";
    const string UserAddIn = "Vendor.User";

    [Fact]
    public async Task InstalledList_SeparatesTheApplicationAddInsFromTheUsersOwn()
    {
        string work = Path.Combine(Path.GetTempPath(), "od-it-addin-installed-" + Guid.NewGuid().ToString("N"));
        string config = Directory.CreateDirectory(Path.Combine(work, "config")).FullName;
        WriteUserAddIn(Path.Combine(config, "AddIns", UserAddIn));
        try
        {
            // No opt-in: an instance started with -configdir: keeps user add-ins, under that directory.
            using var ide = await IsolatedIde.StartAsync(config);

            var shown = await ide.InvokeAsync("od.addin-manager.show");
            Assert.True(shown.GetProperty("success").GetBoolean(), shown.ToString());

            // The window starts without the application's own add-ins, exactly like every other built-in one,
            // while the user's add-in is already listed.
            var state = await ide.InvokeAsync("od.addin-manager.state");
            Assert.DoesNotContain(Entries(state), e => e.GetProperty("id").GetString() == Git);
            Assert.Contains(Entries(state), e => e.GetProperty("id").GetString() == UserAddIn);

            var toggled = await ide.InvokeAsync("od.addin-manager.show-preinstalled", true);
            Assert.True(toggled.GetProperty("success").GetBoolean(), toggled.ToString());
            state = await WaitAsync(ide, s => Entries(s).Any(e => e.GetProperty("id").GetString() == Git),
                "the Git add-in to be listed with the preinstalled add-ins");

            JsonElement git = Entry(state, Git);
            Assert.True(git.GetProperty("installed").GetBoolean(), git.ToString());
            Assert.True(git.GetProperty("preinstalled").GetBoolean(), git.ToString());
            Assert.False(git.GetProperty("uninstallable").GetBoolean(), git.ToString());
            Assert.False(git.GetProperty("uninstall").GetBoolean(), git.ToString());

            JsonElement user = Entry(state, UserAddIn);
            Assert.True(user.GetProperty("installed").GetBoolean(), user.ToString());
            Assert.False(user.GetProperty("preinstalled").GetBoolean(), user.ToString());
            Assert.True(user.GetProperty("uninstallable").GetBoolean(), user.ToString());
            Assert.True(user.GetProperty("uninstall").GetBoolean(), user.ToString());
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    // Tools > AddIn Manager: the real command shows the manager in a Keystone dialog (Shell().ShowDialogAsync with the
    // view in a WpfControlWrapper), titled as before, whose Close button ends it.
    [Fact]
    public async Task ToolsMenu_ShowsTheManagerInAKeystoneDialog()
    {
        string work = Path.Combine(Path.GetTempPath(), "od-it-addin-dialog-" + Guid.NewGuid().ToString("N"));
        string config = Directory.CreateDirectory(Path.Combine(work, "config")).FullName;
        try
        {
            using var ide = await IsolatedIde.StartAsync(config);
            var started = await ide.InvokeAsync("od.menu.start-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.AddInManager2.ShowAddInManagerCommand");
            Assert.True(started.GetProperty("success").GetBoolean() && started.GetProperty("started").GetBoolean(), started.ToString());

            JsonElement read = default;
            for (int i = 0; i < 300; i++)
            {
                read = await ide.InvokeAsync("od.extension-dialog.read", "CloseButton");
                if (read.GetProperty("success").GetBoolean() && read.GetProperty("shown").GetBoolean())
                    break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.True(read.GetProperty("shown").GetBoolean(), "The AddIn Manager dialog never showed: " + read);
            Assert.Equal("AddIn Manager", read.GetProperty("title").GetString());

            var clicked = await ide.InvokeAsync("od.extension-dialog.click", "CloseButton");
            Assert.True(clicked.GetProperty("executed").GetBoolean(), clicked.ToString());
            for (int i = 0; i < 100 && read.GetProperty("shown").GetBoolean(); i++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
                read = await ide.InvokeAsync("od.extension-dialog.read", "CloseButton");
            }
            Assert.False(read.GetProperty("shown").GetBoolean(), "The dialog is still shown: " + read);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    /// <summary>A manifest in the user add-in directory, the shape an installed package takes after a restart.</summary>
    static void WriteUserAddIn(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, UserAddIn + ".addin"), """
            <AddIn name="User Add-in" author="x" copyright="x" url="https://example.com/" description="Installed by the user">
              <Manifest><Identity name="Vendor.User" version="1.0.0" /><Dependency addin="SharpDevelop" version="0.0-99.0" /></Manifest>
              <Runtime><Import assembly=":ICSharpCode.SharpDevelop" /></Runtime>
            </AddIn>
            """);
    }

    static IEnumerable<JsonElement> Entries(JsonElement state) =>
        state.GetProperty("lists").EnumerateArray()
            .Single(l => l.GetProperty("type").GetString() == "InstalledAddInsViewModel")
            .GetProperty("entries").EnumerateArray();

    static JsonElement Entry(JsonElement state, string id) =>
        Entries(state).Single(e => e.GetProperty("id").GetString() == id);

    static async Task<JsonElement> WaitAsync(IsolatedIde ide, Func<JsonElement, bool> condition, string what)
    {
        JsonElement last = default;
        bool ok = await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            last = await ide.InvokeAsync("od.addin-manager.state");
            return condition(last);
        }, TimeSpan.FromSeconds(60));
        Assert.True(ok, $"Timed out waiting for {what}: {last}\n{ide.Output}");
        return last;
    }
}
