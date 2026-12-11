using ICSharpCode.PackageManagement;
using NuGet;
using Xunit;

namespace OpenDevelop.Base.Tests;

// nuget.org reports more downloads for its most popular packages than NuGet.Core's 32-bit DownloadCount can hold. The
// Manage Packages window must show the real number and order by it.
public sealed class PackageDownloadCountTests
{
	const long Newtonsoft = 10_038_357_843;

	static NuGetSearchResultPackage Package(string id, long? downloads) =>
		new(id, "1.0.0", id, null, null, null, null, null, null, downloads, null, true, false, null);

	static PackageViewModel ViewModel(IPackage package) =>
		new(null, new PackageFromRepository(package, null), null, null, null, null);

	[Theory]
	[InlineData(Newtonsoft)]
	[InlineData((long)int.MaxValue + 1)]
	[InlineData(42)]
	[InlineData(0)]
	public void TheDetailPaneShowsTheFullCount(long downloads)
	{
		var viewModel = ViewModel(Package("A", downloads));

		Assert.True(viewModel.HasDownloadCount);
		Assert.Equal(downloads, viewModel.DownloadCount);
	}

	[Fact]
	public void AnUnknownCountIsNotShown() => Assert.False(ViewModel(Package("A", null)).HasDownloadCount);

	[Fact]
	public void TheLegacyCountIsCappedInsteadOfOverflowing() =>
		Assert.Equal(int.MaxValue, ((IPackage)Package("A", Newtonsoft)).DownloadCount);

	[Fact]
	public void AvailablePackagesAreOrderedByTheFullCount()
	{
		using var viewModel = new SearchResults(Package("Small", 5), Package("Billions", 3_000_000_000), Package("Most", Newtonsoft));

		Assert.Equal(new[] { "Most", "Billions", "Small" }, viewModel.GetPackagesFromPackageSource().Select(package => package.Id));
	}

	sealed class SearchResults(params IPackage[] packages)
		: AvailablePackagesViewModel(null, new PackageManagementEvents(), null, null, null)
	{
		protected override IQueryable<IPackage> GetAllPackages(string searchCriteria) => packages.AsQueryable();
	}
}
