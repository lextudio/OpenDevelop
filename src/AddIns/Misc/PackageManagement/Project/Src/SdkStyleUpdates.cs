// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop.NuGet;
using NuGet.Frameworks;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// The newer versions available for the packages an SDK-style project references, asked of the feeds the dialog works
	/// with through NuGet.Protocol (<see cref="NuGetPackageUpdateService"/>), as the legacy package objects the Updates tab
	/// shows. The legacy engine asked a placeholder repository that knows no packages, so this tab was always empty.
	/// </summary>
	static class SdkStyleUpdates
	{
		public static IList<NuGet.IPackage> Get(
			IEnumerable<NuGet.IPackage> installed, string? searchTerms, bool includePrerelease, IReadOnlyList<NuGetFramework>? projectFrameworks = null, Action<int, int>? progress = null, CancellationToken cancellationToken = default)
			=> Get(installed, searchTerms, includePrerelease, _ => projectFrameworks, progress, cancellationToken);

		/// <param name="frameworksOf">The target frameworks an update of the package with this id has to suit.</param>
		/// <param name="progress">Called with the number of packages that were checked, and of all.</param>
		public static IList<NuGet.IPackage> Get(
			IEnumerable<NuGet.IPackage> installed, string? searchTerms, bool includePrerelease, Func<string, IReadOnlyList<NuGetFramework>?> frameworksOf, Action<int, int>? progress = null, CancellationToken cancellationToken = default)
		{
			var references = installed
				.Where(package => string.IsNullOrWhiteSpace(searchTerms)
					|| package.Id.Contains(searchTerms, StringComparison.OrdinalIgnoreCase)
					|| (package.Title ?? string.Empty).Contains(searchTerms, StringComparison.OrdinalIgnoreCase))
				.Select(package => new SdkStylePackageReference(package.Id, package.Version.ToString()))
				.ToList();
			// Called from the tab's background task, so waiting here blocks no UI thread.
			var allSources = PackageFeeds.Current();
			var mapping = PackageFeeds.CurrentMapping().Mapping;
			var updateService = new NuGetPackageUpdateService();
			var updates = new List<NuGetPackageUpdateResult>();
			int done = 0;
			progress?.Invoke(done, references.Count);
			foreach (SdkStylePackageReference reference in references) {
				var sources = PackageFeeds.ApplyMapping(allSources, mapping, reference.Id);
				updates.AddRange(updateService
					.GetUpdatesAsync(sources, new[] { reference }, includePrerelease, cancellationToken, frameworksOf(reference.Id))
					.GetAwaiter().GetResult());
				progress?.Invoke(++done, references.Count);
			}
			return updates
				.Where(update => update.Metadata != null)
				.Select(update => (NuGet.IPackage)NuGetPackageSearchService.ToPackage(update.Metadata!))
				.ToList();
		}
	}
}
