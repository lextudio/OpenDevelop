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

using System;
using System.IO;
using System.Threading;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Retries a file write that Windows refuses because another process briefly holds the file open.
	/// Right after a solution opens, a design-time build or the language host reads the project files;
	/// a save that lands in that window fails with a sharing violation although nothing is wrong.
	/// </summary>
	public static class SharingViolationRetry
	{
		const int ErrorSharingViolation = unchecked((int)0x80070020);
		const int ErrorLockViolation = unchecked((int)0x80070021);

		/// <summary>True for the IOException Windows raises when another handle denies the access.</summary>
		public static bool IsSharingViolation(Exception ex)
			=> ex is IOException && (ex.HResult == ErrorSharingViolation || ex.HResult == ErrorLockViolation);

		/// <summary>Runs <paramref name="write"/>, retrying only sharing violations, at most
		/// <paramref name="attempts"/> times in all, <paramref name="delay"/> apart. Any other exception,
		/// and the last sharing violation, propagate unchanged.</summary>
		public static void Run(Action write, int attempts = 10, TimeSpan? delay = null)
		{
			if (write == null)
				throw new ArgumentNullException(nameof(write));
			if (attempts < 1)
				throw new ArgumentOutOfRangeException(nameof(attempts));
			TimeSpan wait = delay ?? TimeSpan.FromMilliseconds(200);
			for (int attempt = 1; ; attempt++) {
				try {
					write();
					return;
				} catch (IOException ex) when (attempt < attempts && IsSharingViolation(ex)) {
					Thread.Sleep(wait);
				}
			}
		}
	}
}
