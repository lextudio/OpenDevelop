// Copyright (c) 2026 LeXtudio Inc.
// This code is distributed under the MIT license (for details please see \doc\license.txt)

using System;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	/// <summary>
	/// Decides which lines of the design host the Output pad shows. "design-host:" is about the user's project (an assembly that is
	/// missing, a style that fails), and lines without a prefix come from the user's own controls. The rest tells how the host
	/// draws, and belongs in the log.
	/// </summary>
	public sealed class WpfHostOutput
	{
		const string Internal = "WpfDesign.SurfaceHost:";

		volatile bool lastWasForUser = true;

		public bool IsForUser(string line)
		{
			// The stack trace of an exception goes where its first line went.
			if (line.Length == 0 || char.IsWhiteSpace(line[0]) || line.StartsWith("---", StringComparison.Ordinal))
				return lastWasForUser;
			return lastWasForUser = !line.StartsWith(Internal, StringComparison.Ordinal)
				|| line.StartsWith(Internal + " fatal ", StringComparison.Ordinal);
		}
	}
}
