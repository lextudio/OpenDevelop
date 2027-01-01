using ICSharpCode.SharpDevelop.Templates;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class AspNetCoreSdkTemplateTests
{
    [Fact]
    public async Task DiscoversAndInstantiatesCurrentSdkWebApiTemplate()
    {
        using var service = new TemplateDiscoveryService();
        var cancellationToken = TestContext.Current.CancellationToken;
        var templates = await service.GetInstalledTemplatesAsync(cancellationToken);
        // Short names intentionally span SDK major versions when several targeting packs are
		// installed. The product is hosted by net11, but users must still be able to create
		// a net10 application while that runtime is installed alongside it.
		int major = InstalledMajor(templates);
		var webApi = Assert.Single(templates, t => t.Identity == $"Microsoft.Web.WebApi.CSharp.{major}.0");
        var authentication = Assert.Single(webApi.TemplateParameters, parameter => parameter.Name == "auth");
        Assert.Equal("choice", authentication.DataType);
        Assert.NotEmpty(authentication.Choices!);
		var blazor = Assert.Single(templates, t => t.Identity == $"Microsoft.Web.Blazor.CSharp.{major}.0");
        var framework = Assert.Single(blazor.TemplateParameters, parameter => parameter.Name == "Framework");
		Assert.Contains($"net{major}.0", framework.Choices!.Values);
        var directory = Path.Combine(Path.GetTempPath(), "opendevelop-webapi-template-" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = await service.InstantiateAsync(webApi, "ModernWebApi", directory,
                new Dictionary<string, string?> { ["no-https"] = "true", ["no-openapi"] = "true" }, cancellationToken);
            Assert.True(result.Success, result.ErrorMessage);
            var project = Assert.Single(Directory.EnumerateFiles(directory, "*.csproj"));
            Assert.Contains("Microsoft.NET.Sdk.Web", await File.ReadAllTextAsync(project, cancellationToken));
            Assert.True(File.Exists(Path.Combine(directory, "Program.cs")));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    // What the New Project window passes when no option is changed: empty port boxes used to become port 0.
    [Fact]
    public async Task WebApiWithUntouchedOptions_GetsFreePorts()
    {
        using var service = new TemplateDiscoveryService();
        var cancellationToken = TestContext.Current.CancellationToken;
        var templates = await service.GetInstalledTemplatesAsync(cancellationToken);
        var webApi = templates.Single(t => t.Identity == $"Microsoft.Web.WebApi.CSharp.{InstalledMajor(templates)}.0");
        var parameters = new Dictionary<string, string?>();
        foreach (var option in webApi.TemplateParameters.Where(p => !p.IsName && p.Name != "language" && p.Name != "type"))
            option.Store(parameters, option.DataType == "bool" ? option.DefaultValue ?? "false" : option.DefaultValue ?? "");
        Assert.Empty(parameters);

        var directory = Path.Combine(Path.GetTempPath(), "opendevelop-webapi-ports-" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = await service.InstantiateAsync(webApi, "Ports", directory, parameters, cancellationToken);
            Assert.True(result.Success, result.ErrorMessage);
            var settings = await File.ReadAllTextAsync(Path.Combine(directory, "Properties", "launchSettings.json"), cancellationToken);
            Assert.Matches(@"http://localhost:[1-9]\d+", settings);
            Assert.DoesNotContain("localhost:0", settings);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    // A web page has neither the thread nor the system-wide mutex that writing to the engine's store takes.
    [Fact]
    public async Task ProductTemplates_AreFoundWithoutTheEnginesStore()
    {
        string id = "opendevelop-test-" + Guid.NewGuid().ToString("N");
        // One list of installed packages for every program on the engine, and a folder for each.
        string engine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".templateengine");
        string installed = Path.Combine(engine, "packages.json");
        string package = Directory.CreateTempSubdirectory("opendevelop-template-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(package, ".template.config"));
            File.WriteAllText(Path.Combine(package, ".template.config", "template.json"), """
                { "author": "x", "classifications": [ "Test" ], "identity": "OpenDevelop.Tests.One", "name": "One", "shortName": "one", "tags": { "type": "project", "opens": "folder" } }
                """);
            File.WriteAllText(Path.Combine(package, "one.txt"), "one");
            using var service = new TemplateDiscoveryService(TemplateEngineHost.Create(id, new ProductTemplatePackages(() => [package])));
            var cancellationToken = TestContext.Current.CancellationToken;

            var template = Assert.Single(await service.GetInstalledTemplatesAsync(cancellationToken), summary => summary.Identity == "OpenDevelop.Tests.One");
            Assert.True(template.OpensFolder);
            Assert.DoesNotContain(template.TemplateParameters, parameter => parameter.Name == "opens");
            var result = await service.InstantiateAsync(template, "New", Path.Combine(package, "out"), null, cancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.True(File.Exists(Path.Combine(package, "out", "one.txt")));
            Assert.False(File.Exists(installed) && File.ReadAllText(installed).Contains(Path.GetFileName(package)));
        }
        finally
        {
            Directory.Delete(package, recursive: true);
            if (Directory.Exists(Path.Combine(engine, id)))
                Directory.Delete(Path.Combine(engine, id), recursive: true);
        }
    }

    // A new class had the namespace of the template, Company.ClassLibrary1; `dotnet new` takes that of the project.
    [Theory]
    [InlineData("DotNet.Common.Class.CSharp", "My.App", "namespace My.App;")]
    [InlineData("DotNet.Common.Class.CSharp", "My-App", "namespace My_App;")]  // what the SDK gives for My-App.csproj
    [InlineData("DotNet.Common.Class.CSharp", null, "namespace _3D_Viewer;")]
    [InlineData("DotNet.Common.Class.VisualBasic", "My.App", "Public Class Item")]  // the compiler adds the root namespace
    [InlineData("DotNet.Common.Class.CSharp", "My.App", "class Item", "Item.cs")]  // typed with its extension: not Item.cs.cs
    [InlineData("DotNet.Common.Class.CSharp", "My.App", "class Item\n", "Item.Part")]  // no extension of a file: the name stays, and the class is a part of Item
    [InlineData("DotNet.Common.Class.CSharp", "Item.Part", "namespace Item.Part;", "Item.Part")]
    [InlineData("DotNet.Common.Class.CSharp", "My.App", "class my_item\n", "my-item")]
    [InlineData("DotNet.Common.Class.VisualBasic", "My.App", "Public Class _3Items\n", "3Items")]
    public async Task NewItem_HasTheRootNamespaceOfTheProject(string identity, string? rootNamespace, string expected, string name = "Item")
    {
        string id = "opendevelop-test-" + Guid.NewGuid().ToString("N");
        string directory = Directory.CreateTempSubdirectory("opendevelop-template-").FullName;
        try
        {
            var project = new ProjectBindSource(name => name == "RootNamespace" ? rootNamespace : null) { RootNamespaceFallback = "3D Viewer" };
            using var service = new TemplateDiscoveryService(TemplateEngineHost.Create(id, new ProductTemplatePackages(TemplateDiscoveryService.ProductPackages), project: project));
            var cancellationToken = TestContext.Current.CancellationToken;

            var template = Assert.Single(await service.GetInstalledTemplatesAsync(cancellationToken), summary => summary.Identity == identity);
            var result = await service.InstantiateAsync(template, name, directory, null, cancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            string file = Assert.Single(Directory.GetFiles(directory));
            Assert.Equal(name == "Item.cs" ? "Item" : name, Path.GetFileNameWithoutExtension(file));
            string code = File.ReadAllText(file).ReplaceLineEndings("\n");
            Assert.Contains(expected, code);
            Assert.Equal(identity.EndsWith("CSharp"), code.Contains("namespace", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            string engine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".templateengine", id);
            if (Directory.Exists(engine))
                Directory.Delete(engine, recursive: true);
        }
    }

    // A class made in the folder Models was in My.App, and a window made there in My.App.Models.
    [Theory]
    [InlineData("Class", "C#", "Models/Old data", "namespace My.App.Models.Old_data;")]
    [InlineData("Interface", "C#", "Models", "namespace My.App.Models;")]
    [InlineData("Record", "C#", "Models", "namespace My.App.Models;")]
    [InlineData("Struct", "C#", "Models", "namespace My.App.Models;")]
    [InlineData("Enum", "C#", "Models", "namespace My.App.Models;")]
    [InlineData("Class", "C#", "", "namespace My.App;")]
    [InlineData("Class", "C#", "../Shared", "namespace My.App;")]
    [InlineData("Class", "VB", "Models", null)]
    public async Task NewItem_HasTheNamespaceOfItsFolder(string kind, string language, string folder, string? expected)
    {
        string id = "opendevelop-test-" + Guid.NewGuid().ToString("N");
        string directory = Directory.CreateTempSubdirectory("opendevelop-template-").FullName;
        try
        {
            string target = Path.GetFullPath(Path.Combine(directory, "App", folder));
            var project = FileChangeWatcherTests.Answering<ICSharpCode.SharpDevelop.Project.IProject>.Create((name, _) => name switch {
                "get_Name" => "My.App", "get_Language" => language, "get_Directory" => (object)ICSharpCode.Core.DirectoryName.Create(Path.Combine(directory, "App")), _ => null
            });
            using var service = new TemplateDiscoveryService(TemplateEngineHost.Create(id, new ProductTemplatePackages(TemplateDiscoveryService.ProductPackages),
                project: new ProjectBindSource(project, target)));
            var cancellationToken = TestContext.Current.CancellationToken;
            string identity = $"DotNet.Common.{kind}.{(language == "VB" ? "VisualBasic" : "CSharp")}";
            var template = (await service.GetInstalledTemplatesAsync(cancellationToken)).First(summary => summary.Identity == identity);

            var result = await service.InstantiateAsync(template, "Item", target, null, cancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            string code = File.ReadAllText(Assert.Single(Directory.GetFiles(target)));
            Assert.Equal(expected, code.Split('\n').Select(line => line.Trim()).SingleOrDefault(line => line.StartsWith("namespace", StringComparison.OrdinalIgnoreCase)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            string engine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".templateengine", id);
            if (Directory.Exists(engine))
                Directory.Delete(engine, recursive: true);
        }
    }

    // These ask for the namespace in an option and wrote their placeholder, MyApp.Namespace.
    [Fact]
    public async Task NewItem_OfAspNetCore_HasTheNamespaceOfItsFolder()
    {
        string id = "opendevelop-test-" + Guid.NewGuid().ToString("N");
        string directory = Directory.CreateTempSubdirectory("opendevelop-template-").FullName;
        try
        {
            string project = Path.Combine(directory, "Web.csproj"), pages = Path.Combine(directory, "Pages");
            File.WriteAllText(project, """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <OutputType>Library</OutputType>
                    <RootNamespace>My.App</RootNamespace>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                </Project>
                """);
            var source = new ProjectBindSource(name => name == "RootNamespace" ? "My.App" : null) { Folder = "Pages", AddsFolderToRootNamespace = true };
            using var service = new TemplateDiscoveryService(source, id, TemplateDiscoveryService.ProductPackages);
            var cancellationToken = TestContext.Current.CancellationToken;
            var templates = await service.GetInstalledTemplatesAsync(cancellationToken);
            async Task<string> Add(string group, string name, string file, Dictionary<string, string?>? options = null)
            {
                var template = templates.Where(t => t.GroupIdentity == group || t.Identity == group).OrderByDescending(t => t.DotNetVersion).First();
                var option = template.TemplateParameters.Single(parameter => parameter.Name == "namespace");
                Assert.Equal("My.App.Pages", option.DefaultValue); // what the box shows
                var result = await service.InstantiateAsync(template, name, pages, options, cancellationToken);
                Assert.True(result.Success, result.ErrorMessage);
                return File.ReadAllText(Path.Combine(pages, file));
            }

            const string mvc = "Microsoft.AspNetCore.Mvc.";
            Assert.Contains("namespace My.App.Pages", await Add(mvc + "ApiController", "ValuesController", "ValuesController.cs"));
            Assert.Contains("namespace My.App.Pages", await Add(mvc + "MvcController", "HomeController", "HomeController.cs", new() { ["namespace"] = " " })); // an emptied box
            Assert.Contains("@model My.App.Pages.StartModel", await Add(mvc + "RazorPage", "Start", "Start.cshtml"));
            Assert.Contains("namespace My.App.Pages", File.ReadAllText(Path.Combine(pages, "Start.cshtml.cs")));
            Assert.Contains("@model My.App.Pages.my_pageModel", await Add(mvc + "RazorPage", "my-page", "my-page.cshtml"));
            Assert.Contains("class my_pageModel : PageModel", File.ReadAllText(Path.Combine(pages, "my-page.cshtml.cs")));
            Assert.Contains("@namespace My.App.Pages", await Add(mvc + "ViewImports", "_ViewImports", "_ViewImports.cshtml"));
            // The component of .NET 10, which the IDE offers where that is installed too, has no class of its own and asks for no namespace.
            const string component = "Microsoft.AspNetCore.Components.RazorComponent";
            if (templates.Where(t => t.GroupIdentity == component).Max(t => t.DotNetVersion) >= 11)
                Assert.Contains("namespace My.App.Pages", await Add(component, "Counter", "Counter.razor.cs", new() { ["use-code-behind"] = "true" }));
            else
                Assert.DoesNotContain(templates.Single(t => t.GroupIdentity == component).TemplateParameters, parameter => parameter.Name == "namespace");
            Assert.Contains("csharp_namespace = \"My.App.Pages\"", await Add("Microsoft.Web.Grpc.Protobuf", "greet", "greet.proto"));
            Assert.Contains("namespace Mine", await Add(mvc + "ApiController", "OwnController", "OwnController.cs", new() { ["namespace"] = "Mine" }));

            await DesktopItemTemplateTests.BuildProject(project);

            // Without a project nothing is known.
            using var alone = new TemplateDiscoveryService(null, id, TemplateDiscoveryService.ProductPackages);
            Assert.All((await alone.GetInstalledTemplatesAsync(cancellationToken)).SelectMany(t => t.TemplateParameters).Where(parameter => parameter.Name == "namespace"),
                parameter => Assert.False(parameter.ReplacesDefault));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            string engine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".templateengine", id);
            if (Directory.Exists(engine))
                Directory.Delete(engine, recursive: true);
        }
    }

    [Fact]
    public void NewItem_NamesTheClassAlikeInXamlAndCodeButKeepsFileNames()
    {
        Assert.Equal("""<Window x:Class="My.App.Main" Tag="Main.View.xaml" Title="Main">""",
            ItemClassName.Correct("""<Window x:Class="My.App.Main.View" Tag="Main.View.xaml" Title="Main.View">""", "Main.View", ItemClassName.For("Main.View")));
        Assert.Equal("Item", ItemClassName.For("Item"));
        Assert.Equal("", ItemClassName.For(".hidden"));
    }

    // New Item offered none of these since the templates of SharpDevelop are gone. Those without a language are for every project.
    [Theory]
    [InlineData("ResourceFile", "Text.fr.resx", "Text.fr.resx", "</root>")]
    [InlineData("ResourceFile", "Text", "Text.resx", "</root>")]
    [InlineData("TextFile", "Notes", "Notes.txt", "")]
    [InlineData("EmptyFile", "Shapes.fs", "Shapes.fs", "")]
    [InlineData("EmptyFile", "Planets.tt", "Planets.tt", "")]
    [InlineData("XmlFile", "Data.xml", "Data.xml", "<Data>")]
    [InlineData("HtmlPage", "index.html", "index.html", "<title>index</title>")]
    [InlineData("StyleSheet", "site.css", "site.css", "body")]
    [InlineData("JavaScriptFile", "app.js", "app.js", "")]
    [InlineData("FSharpFile", "Shapes.fs", "Shapes.fs", "module Shapes")]
    [InlineData("FSharpFile", "my-shapes", "my-shapes.fs", "module my_shapes")]
    [InlineData("FSharpScript", "build.fsx", "build.fsx", "dotnet fsi build.fsx")]
    public async Task NewItem_OffersTheGeneralFiles(string template, string name, string expectedFile, string expected)
    {
        string id = "opendevelop-test-" + Guid.NewGuid().ToString("N");
        string directory = Directory.CreateTempSubdirectory("opendevelop-template-").FullName;
        try
        {
            using var service = new TemplateDiscoveryService(TemplateEngineHost.Create(id, new ProductTemplatePackages(
                () => [Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "Main", "SharpDevelop", "Templates", "Bundled", template)])));
            var cancellationToken = TestContext.Current.CancellationToken;

            var summary = Assert.Single(await service.GetInstalledTemplatesAsync(cancellationToken), t => t.Identity == $"OpenDevelop.Templates.{template}.Item");
            Assert.Equal(template.StartsWith("FSharp") ? "F#" : null, summary.Language);
            Assert.Equal("item", summary.Tags["type"]);
            var result = await service.InstantiateAsync(summary, name, directory, null, cancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            string file = Assert.Single(Directory.GetFiles(directory));
            Assert.Equal(expectedFile, Path.GetFileName(file));
            Assert.Contains(expected, File.ReadAllText(file));
            if (Path.GetExtension(file) is ".resx" or ".xml")
                System.Xml.Linq.XDocument.Load(file);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            string engine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".templateengine", id);
            if (Directory.Exists(engine))
                Directory.Delete(engine, recursive: true);
        }
    }

    [Fact]
    public void NewItem_ListsTheTemplatesOfTheProjectsLanguageFirst()
    {
        static TemplateSummary Item(string name, string? language) => new(name, name, name, null,
            language is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["language"] = language }, null, [], []);
        TemplateSummary[] templates = [Item("App", "C#"), Item("Text", null), Item("Script", "F#"), Item("File", "F#"), Item("Empty", null)];

        Assert.Equal(["File", "Script", "Empty", "Text", "App"], TemplateSummary.OrderItemsFor("F#", templates).Select(t => t.Name));
        Assert.Equal(["App", "Empty", "File", "Script", "Text"], TemplateSummary.OrderItemsFor(null, templates).Select(t => t.Name));
    }

    [Theory]
    [InlineData("class library", 0)]
    [InlineData("CLASSLIB", 0)]
    [InlineData("library", 1)]
    [InlineData("netstandard", 2)]
    [InlineData("C#", 2)]
    [InlineData("console", -1)]
    [InlineData("", 0)]
    public void Search_PrefersTheNameToTheDescription(string query, int rank) =>
        Assert.Equal(rank, new TemplateSummary("id", "Class Library", "classlib", "For .NET or netstandard",
            new Dictionary<string, string> { ["language"] = "C#" }, null, [], []).SearchRank(query));

    // Ubuntu, search "wpf": Microsoft's template was the first hit and selected, and its project does not build there.
    [Theory]
    [InlineData("wpf", "OpenAvalon.Templates.Wpf", "Microsoft.Common.WPF")]
    [InlineData("WPF Application", "OpenAvalon.Templates.Wpf", "Microsoft.Common.WPF")]
    [InlineData("winforms", "OpenAvalon.Templates.WinForms", "Microsoft.Common.WinForms")]
    [InlineData("windows forms app", "OpenAvalon.Templates.WinForms", "Microsoft.Common.WinForms")]
    [InlineData("", "Microsoft.Common.Console", "Microsoft.Common.WPF")]
    public async Task NewProject_OffersWindowsOnlyTemplatesLast_OutsideWindows(string query, string selected, string windowsOnly)
    {
        string id = "opendevelop-test-" + Guid.NewGuid().ToString("N");
        try
        {
            using var service = new TemplateDiscoveryService(TemplateEngineHost.Create(id, new ProductTemplatePackages(
                TemplateDiscoveryService.ProductPackages)));
            var templates = (await service.GetInstalledTemplatesAsync(TestContext.Current.CancellationToken))
                .Where(t => t.Tags.GetValueOrDefault("type") != "item" && t.SearchRank(query) >= 0).ToArray();
            // C# and VB; what their names say must not count.
            Assert.All(templates.Where(t => t.Identity.StartsWith("Microsoft.") && (t.Categories.Contains("WPF") || t.Categories.Contains("WinForms"))),
                t => Assert.True(t.IsForWindowsOnly, t.Identity));
            Assert.All(templates.Where(t => t.Identity.StartsWith("OpenAvalon.")), t => Assert.False(t.IsForWindowsOnly, t.Identity));
            string? Group(IReadOnlyList<IReadOnlyList<TemplateLanguageChoice>> list, int index) => list[index][0].Template.GroupIdentity;

            foreach (var last in new[] { null, "Microsoft.Common.WPF.VisualBasic.10.0", "Microsoft.Common.WinForms.CSharp.11.0" })
            {
                // Also as the template used most recently
                var ordered = TemplateListOrder.Create(templates, query, onWindows: false, choice => choice[0].Template.IsForWindowsOnly ? 0 : 1);
                var ranks = ordered.Select(choice => choice[0].Template.IsForWindowsOnly).ToArray();
                Assert.Contains(true, ranks);
                Assert.Equal(ranks.Order(), ranks);
                Assert.Equal(selected, Group(ordered, TemplateListOrder.Preselect(ordered, query, onWindows: false, last)));
            }

            var onWindows = TemplateListOrder.Create(templates, query, onWindows: true);
            Assert.Equal(onWindows.OrderBy(choice => choice[0].Template.SearchRank(query)), onWindows);
            if (query.Length > 0)
                Assert.Equal(windowsOnly, Group(onWindows, 0));
            string saved = templates.First(t => t.GroupIdentity == windowsOnly).Identity;
            Assert.Equal(windowsOnly, Group(onWindows, TemplateListOrder.Preselect(onWindows, query, onWindows: true, saved)));
        }
        finally
        {
            string engine = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".templateengine", id);
            if (Directory.Exists(engine))
                Directory.Delete(engine, recursive: true);
        }
    }

    // Without the property the SDK refuses to build these projects on macOS and Linux (NETSDK1100).
    [Theory]
    [InlineData("Microsoft.Common.WPF", "C#")]
    [InlineData("Microsoft.Common.WinForms", "VB")]
    public async Task NewProject_CanSetEnableWindowsTargeting(string group, string language)
    {
        using var service = new TemplateDiscoveryService();
        var cancellationToken = TestContext.Current.CancellationToken;
        var template = (await service.GetInstalledTemplatesAsync(cancellationToken)).First(t => t.GroupIdentity == group && t.Language == language);
        string directory = Directory.CreateTempSubdirectory("opendevelop-template-").FullName;
        try
        {
            Assert.True((await service.InstantiateAsync(template, "New", directory, null, cancellationToken)).Success);
            string project = Assert.Single(Directory.GetFiles(directory, "*proj"));
            var before = File.ReadAllBytes(project);

            Assert.True(TemplateSummary.EnableWindowsTargeting(project));
            Assert.True(TemplateSummary.EnableWindowsTargeting(project)); // once

            var property = Assert.Single(System.Xml.Linq.XDocument.Load(project).Descendants("EnableWindowsTargeting"));
            Assert.Equal("true", property.Value);
            Assert.Equal("PropertyGroup", property.Parent!.Name.LocalName);
            var after = File.ReadAllLines(project);
            string line = Assert.Single(after, text => text.Contains("EnableWindowsTargeting"));
            Assert.Equal("    <EnableWindowsTargeting>true</EnableWindowsTargeting>", line);
            File.WriteAllBytes(project + ".before", before);
            Assert.Equal(File.ReadAllLines(project + ".before"), after.Where(text => text != line));
            Assert.Equal(before[0], File.ReadAllBytes(project)[0]); // the byte order mark
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>.NET 10 where the SDK has its runtime, else the newest version: what New Project starts with.</summary>
    static int InstalledMajor(IReadOnlyList<TemplateSummary> templates) =>
        TemplateLanguageChoice.Create(templates.Where(t => t.GroupIdentity == "Microsoft.Web.WebApi")).First().Template.DotNetVersion!.Value;

    // The templates of OpenAvalon name net10.0; without the .NET 10 runtime their program was built, but did not start.
    [Theory]
    [InlineData(new[] { 10, 11 }, "net10.0", null, null)]
    [InlineData(new[] { 11 }, "net11.0", "net11.0", "net10.0")]
    [InlineData(new[] { 9 }, "net10.0", null, null)]  // nothing it offers would run
    [InlineData(new int[0], "net10.0", null, null)]
    public void FrameworkOfAPackageTemplate_IsOneThatRuns(int[] runtimes, string shown, string? passed, string? passedForNet10)
    {
        var choices = new Dictionary<string, string> { ["net10.0"] = ".NET 10", ["net11.0"] = ".NET 11" };
        var template = new TemplateSummary("OpenAvalon.Templates.Wpf.CSharp", "openavalon.wpf", "OpenAvalon WPF Application", null, new Dictionary<string, string>(),
            Parameters: [new TemplateParameterSummary("Framework", "Framework", null, "choice", "net10.0", IsName: false, choices)]);

        var framework = Assert.Single(template.WithRunnableFramework(runtimes.ToHashSet()).TemplateParameters);

        Assert.Equal(shown, framework.DefaultValue);
        var parameters = new Dictionary<string, string?>();
        framework.Store(parameters, framework.DefaultValue);
        Assert.Equal(passed, parameters.GetValueOrDefault("Framework"));
        framework.Store(parameters, "net10.0");
        Assert.Equal(passedForNet10, parameters.GetValueOrDefault("Framework"));
    }

    // An SDK update leaves templates/10.x behind; a project made from it could not be started without the .NET 10 runtime.
    [Theory]
    [InlineData(new[] { 8, 10, 11 }, new[] { 10, 11 }, 10)]
    [InlineData(new[] { 8, 10, 11 }, new[] { 11 }, 11)]
    [InlineData(new[] { 10, 11 }, new int[0], 10)]  // an SDK folder without runtimes says nothing
    [InlineData(new[] { 8, 9 }, new[] { 11 }, null)]
    public void DefaultTemplates_AreForAnInstalledRuntime(int[] templates, int[] runtimes, int? expected)
    {
        Assert.Equal(expected, TemplateDiscoveryService.ChooseTemplateMajor(templates, runtimes.ToHashSet()));
    }

    [Fact]
    public void TemplatesOfAMissingRuntime_AreLeftOut_UnlessThereIsNoOther()
    {
        TemplateSummary Template(string identity, string? group, string? framework = null) => new(identity, "x", "x", null,
            new Dictionary<string, string> { ["language"] = "C#" }, group,
            Parameters: framework is null ? null : new[] { new TemplateParameterSummary("Framework", "Framework", null, "choice", framework, false) });
        var templates = new[] {
            Template("Microsoft.Common.Console.CSharp.10.0", "Microsoft.Common.Console"),
            Template("Microsoft.Common.Console.CSharp.11.0", "Microsoft.Common.Console"),
            // The WPF templates of SDK 11 still call themselves 10.0.
            Template("Microsoft.Common.WPF.CSharp.10.0", "Microsoft.Common.WPF", "net11.0"),
            Template("Microsoft.Web.Old.CSharp.10.0", "Microsoft.Web.Old"),
            Template("Vendor.App.CSharp.10.0", "Microsoft.Common.Console"),
        };

        Assert.Equal(new[] { "Microsoft.Common.Console.CSharp.11.0", "Microsoft.Common.WPF.CSharp.10.0", "Microsoft.Web.Old.CSharp.10.0", "Vendor.App.CSharp.10.0" },
            TemplateDiscoveryService.WithoutMissingRuntimes(templates, new HashSet<int> { 11 }).Select(t => t.Identity));
        Assert.Equal(5, TemplateDiscoveryService.WithoutMissingRuntimes(templates, new HashSet<int> { 10, 11 }).Count);
    }

    [Fact]
    public void ChangedOption_IsPassed_AndOneSetBackIsNot()
    {
        var parameters = new Dictionary<string, string?>();
        var port = new TemplateParameterSummary("port", "port", null, "integer", null, false);
        port.Store(parameters, "5080");
        Assert.Equal("5080", parameters["port"]);
        port.Store(parameters, "");
        Assert.Empty(parameters);

        var https = new TemplateParameterSummary("no-https", "no-https", null, "bool", null, false);
        https.Store(parameters, "true");
        Assert.Equal("true", parameters["no-https"]);
        https.Store(parameters, "false");
        Assert.Empty(parameters);
    }

    [Fact]
    public void ListNames_AddTheShortNameOnlyToTemplatesThatShareTheirName()
    {
        TemplateSummary Template(string name, string shortName) => new(shortName, shortName, name, null, new Dictionary<string, string>());

        var names = TemplateListNames.Create(new[] { Template("Console App", "console"), Template("Worker Service", "worker"), Template("Worker Service", "worker2") });

        Assert.Equal(new[] { "Console App", "Worker Service (worker)", "Worker Service (worker2)" }, names);
    }

    [Fact]
    public void LanguageChoices_NameTheDotNetVersionOnlyWhenALanguageRepeats()
    {
        TemplateSummary Console(string language, string version) => new("Console." + language + "." + version, "console", "Console App", null,
            new Dictionary<string, string> { ["language"] = language });

        var choices = TemplateLanguageChoice.Create(new[] { Console("VB", "10.0"), Console("C#", "6.0"), Console("C#", "11.0"), Console("C#", "10.0") });

        Assert.Equal(new[] { "C# (.NET 10)", "C# (.NET 11)", "C# (.NET 6)", "VB" }, choices.Select(c => c.DisplayName));
    }
}
