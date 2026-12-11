// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Linq;
using NuGet;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// A package that knows its full download count. NuGet.Core's <see cref="IPackageMetadata"/> counts in 32 bits,
	/// which the most popular packages on nuget.org have passed.
	/// </summary>
	public interface IPackageTotalDownloadCount
	{
		/// <summary>The number of downloads, or -1 when it is not known.</summary>
		long TotalDownloadCount { get; }
	}

	public static class IPackageExtensions
	{
		/// <summary>
		/// Returns the full download count when the package knows it, otherwise NuGet.Core's 32-bit one.
		/// </summary>
		public static long GetTotalDownloadCount(this IPackage package)
		{
			return package is IPackageTotalDownloadCount total ? total.TotalDownloadCount : package.DownloadCount;
		}

		/// <summary>
		/// Returns description if summary is missing.
		/// </summary>
		public static string SummaryOrDescription(this IPackage package)
		{
			if (String.IsNullOrEmpty(package.Summary))
				return package.Description;
			return package.Summary;
		}
		
		/// <summary>
		/// Returns package Id if it has no title.
		/// </summary>
		public static string GetName(this IPackage package)
		{
			if (String.IsNullOrEmpty(package.Title))
				return package.Id;
			return package.Title;
		}

		public static bool IsProjectPackage(this IPackage package)
		{
			return package.HasProjectContent() ||
				package.DependencySets.SelectMany(p => p.Dependencies).Any();
		}
	}
}
