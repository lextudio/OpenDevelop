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
		// a net10 application while that SDK is installed alongside it.
		var webApi = Assert.Single(templates, t => t.Identity == "Microsoft.Web.WebApi.CSharp.10.0");
        var authentication = Assert.Single(webApi.TemplateParameters, parameter => parameter.Name == "auth");
        Assert.Equal("choice", authentication.DataType);
        Assert.NotEmpty(authentication.Choices!);
		var blazor = Assert.Single(templates, t => t.Identity == "Microsoft.Web.Blazor.CSharp.10.0");
        var framework = Assert.Single(blazor.TemplateParameters, parameter => parameter.Name == "Framework");
		Assert.Equal("net10.0", Assert.Single(framework.Choices!).Value);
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
        var webApi = (await service.GetInstalledTemplatesAsync(cancellationToken)).Single(t => t.Identity == "Microsoft.Web.WebApi.CSharp.10.0");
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
