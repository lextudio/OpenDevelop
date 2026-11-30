// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// Holds byte-for-byte backups of the existing project and CPM files touched by one consolidate
	/// operation. Unless <see cref="Commit"/> is called, disposal restores every file.
	/// </summary>
	public sealed class PackageConsolidationFileTransaction : IDisposable
	{
		readonly Dictionary<string, byte[]> originals;
		bool committed;

		public PackageConsolidationFileTransaction(IEnumerable<string> paths)
		{
			if (paths == null) throw new ArgumentNullException(nameof(paths));
			originals = paths.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
		}

		public void Commit() => committed = true;

		public void Rollback()
		{
			if (committed) return;
			foreach (var original in originals) File.WriteAllBytes(original.Key, original.Value);
			committed = true; // Disposal after an explicit rollback must not write a second time.
		}

		public void Dispose()
		{
			if (!committed) Rollback();
		}
	}
}
