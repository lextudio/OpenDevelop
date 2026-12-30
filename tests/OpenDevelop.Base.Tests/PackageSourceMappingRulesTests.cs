using ICSharpCode.PackageManagement;
using ICSharpCode.SharpDevelop;
using NuGet.Configuration;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class PackageSourceMappingRulesTests : IDisposable
{
	readonly string directory = Path.Combine(Path.GetTempPath(), "od-mapping-" + Guid.NewGuid().ToString("N"));

	public PackageSourceMappingRulesTests()
	{
		SD.TearDownForUnitTests(); // the texts are the English ones only without the resource service that another test may have left
		Directory.CreateDirectory(directory);
	}

	public void Dispose() => Directory.Delete(directory, recursive: true);

	static readonly PackageSource Internal = new("https://internal.example/v3/index.json", "Internal");
	static readonly PackageSource Public = new("https://api.nuget.org/v3/index.json", "NuGet");
	static readonly PackageSource[] Both = { Internal, Public };

	PackageSourceMapping Mapping(string packageSourceMapping)
	{
		File.WriteAllText(Path.Combine(directory, "NuGet.Config"), "<configuration><packageSources><clear /></packageSources>" + packageSourceMapping + "</configuration>");
		return PackageSourceMapping.GetPackageSourceMapping(Settings.LoadSpecificSettings(directory, "NuGet.Config"));
	}

	// The effective (source, pattern) rules of the last Mapping(...) call, as PackageFeeds.CurrentMappingEntries reads them.
	IReadOnlyList<(string Source, string Pattern)> Entries()
		=> new PackageSourceMappingProvider(Settings.LoadSpecificSettings(directory, "NuGet.Config")).GetPackageSourceMappingItems()
			.SelectMany(source => source.Patterns.Select(pattern => (source.Key, pattern.Pattern))).ToArray();

	const string Mapped =
		"<packageSourceMapping><packageSource key=\"Internal\"><package pattern=\"Contoso.*\" /></packageSource>" +
		"<packageSource key=\"NuGet\"><package pattern=\"*\" /></packageSource></packageSourceMapping>";

	[Fact]
	public void WithoutMappingEveryEnabledSourceIsEligible()
	{
		var mapping = Mapping(string.Empty);

		Assert.Same(Both, PackageSourceMappingRules.ApplyMapping(Both, mapping, "Contoso.Core"));
		Assert.Equal("Source mapping is not enabled", PackageSourceMappingRules.MappingStatus(Both, mapping, "Contoso.Core"));
		Assert.Equal("All enabled sources", PackageSourceMappingRules.MappingFor(mapping, "Contoso.Core"));
		Assert.Equal("Not configured", PackageSourceMappingRules.MappingPatternFor(mapping.IsEnabled, Entries(), "Contoso.Core"));
	}

	[Fact]
	public void TheMostSpecificPatternRestrictsAnInternalPackageToItsSource()
	{
		var mapping = Mapping(Mapped);

		var internalOnly = PackageSourceMappingRules.ApplyMapping(Both, mapping, "Contoso.Core");
		Assert.Equal("Internal", Assert.Single(internalOnly).Name);
		Assert.Equal("Contoso.*", PackageSourceMappingRules.MappingPatternFor(mapping.IsEnabled, Entries(), "Contoso.Core"));
		Assert.Equal("Mapped source is available", PackageSourceMappingRules.MappingStatus(Both, mapping, "Contoso.Core"));
		Assert.Equal("NuGet", Assert.Single(PackageSourceMappingRules.ApplyMapping(Both, mapping, "Newtonsoft.Json")).Name);
	}

	[Fact]
	public void AnExactIdBeatsAPrefixPatternWhichBeatsTheCatchAll()
	{
		var mapping = Mapping(
			"<packageSourceMapping><packageSource key=\"NuGet\"><package pattern=\"*\" /></packageSource>" +
			"<packageSource key=\"Internal\"><package pattern=\"Contoso.*\" /><package pattern=\"Contoso.Special\" /></packageSource></packageSourceMapping>");

		Assert.Equal("Contoso.Special", PackageSourceMappingRules.MappingPatternFor(mapping.IsEnabled, Entries(), "contoso.special"));
		Assert.Equal("Contoso.*", PackageSourceMappingRules.MappingPatternFor(mapping.IsEnabled, Entries(), "Contoso.Other"));
		Assert.Equal("*", PackageSourceMappingRules.MappingPatternFor(mapping.IsEnabled, Entries(), "Newtonsoft.Json"));
	}

	[Fact]
	public void SourceNamesMatchIgnoringCase()
	{
		var mapping = Mapping(Mapped);

		Assert.Equal("INTERNAL", Assert.Single(PackageSourceMappingRules.ApplyMapping(new[] { new PackageSource("https://internal.example/v3/index.json", "INTERNAL") }, mapping, "Contoso.Core")).Name);
	}

	[Fact]
	public void ReportsAPackageWhoseMappedSourceIsNotSelected()
	{
		var mapping = Mapping(Mapped);

		var onlyPublic = new[] { Public };
		Assert.Empty(PackageSourceMappingRules.ApplyMapping(onlyPublic, mapping, "Contoso.Core"));
		Assert.Equal("No selected enabled source matches this mapping", PackageSourceMappingRules.MappingStatus(onlyPublic, mapping, "Contoso.Core"));
	}

	[Fact]
	public void ReportsAPackageNoPatternMatches()
	{
		var mapping = Mapping("<packageSourceMapping><packageSource key=\"Internal\"><package pattern=\"Contoso.*\" /></packageSource></packageSourceMapping>");

		Assert.Empty(PackageSourceMappingRules.ApplyMapping(Both, mapping, "Newtonsoft.Json"));
		Assert.Equal("No source-mapping pattern matches this package", PackageSourceMappingRules.MappingStatus(Both, mapping, "Newtonsoft.Json"));
		Assert.Equal("No matching source", PackageSourceMappingRules.MappingFor(mapping, "Newtonsoft.Json"));
		Assert.Equal("No matching pattern", PackageSourceMappingRules.MappingPatternFor(mapping.IsEnabled, Entries(), "Newtonsoft.Json"));
	}

	[Fact]
	public void WarnsWhenSeveralMappedSourcesMatchTheSamePattern()
	{
		var mapping = Mapping(
			"<packageSourceMapping><packageSource key=\"Internal\"><package pattern=\"Shared.*\" /></packageSource>" +
			"<packageSource key=\"NuGet\"><package pattern=\"Shared.*\" /></packageSource></packageSourceMapping>");

		Assert.Equal("Multiple mapped sources match this package", PackageSourceMappingRules.MappingStatus(Both, mapping, "Shared.Lib"));
		Assert.Equal(2, PackageSourceMappingRules.ApplyMapping(Both, mapping, "Shared.Lib").Count);
	}
}
