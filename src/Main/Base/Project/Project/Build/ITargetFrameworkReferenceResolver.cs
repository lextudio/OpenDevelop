// Copyright (c) 2026 LeXtudio Inc.
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.

using System.Collections.Generic;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Optionally implemented by an <see cref="IMSBuildEngine"/>: what MSBuild resolves for one target framework of a
	/// multi-targeted project. The framework's and the packages' assemblies and analyzers only exist after
	/// ResolveReferences, so the evaluation of such a slice has none of them.
	/// </summary>
	public interface ITargetFrameworkReferenceResolver
	{
		/// <summary>
		/// The resolved assembly paths, empty when resolution failed. Never throws. The analyzers of the same run are
		/// recorded in <see cref="ResolvedAnalyzerPaths"/> for this target framework.
		/// </summary>
		IReadOnlyList<string> ResolveReferences(MSBuildBasedProject project, string targetFramework);
	}
}
