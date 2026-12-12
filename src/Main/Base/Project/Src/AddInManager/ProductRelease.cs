// Copyright (c) OpenDevelop contributors. Licensed under the MIT License.

using System;

namespace ICSharpCode.AddInManager2.Model
{
	/// <summary>
	/// Which kind of OpenDevelop build is running: a final release, or a test build (a pre-release such as v6.0.0-rc1, or a
	/// local or CI build that no release tag produced). The release workflow builds with its tag in OD_RELEASE_TAG, which
	/// the generated <c>RevisionClass.ReleaseTag</c> carries; GitVersion's own version cannot tell them apart, because it
	/// labels a release build by the branch it was built on.
	/// </summary>
	public static class ProductRelease
	{
		/// <summary>The release tag this build was made from (<c>v6.0.0</c>, <c>v6.0.0-rc1</c>), or null for a build no release tag made.</summary>
		public static string Tag => string.IsNullOrWhiteSpace(RevisionClass.ReleaseTag) ? null : RevisionClass.ReleaseTag;

		/// <summary>True for a test build: one a pre-release tag made, or one no release tag made.</summary>
		public static bool IsPrereleaseBuild => IsPrerelease(Tag);

		/// <summary>Whether a build from <paramref name="releaseTag"/> is a test build: no tag, or a tag with a pre-release suffix.</summary>
		public static bool IsPrerelease(string releaseTag)
		{
			return string.IsNullOrWhiteSpace(releaseTag) || releaseTag.IndexOf('-') >= 0;
		}
	}
}
