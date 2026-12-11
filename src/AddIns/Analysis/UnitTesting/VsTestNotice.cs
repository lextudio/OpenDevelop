using System.Collections.Generic;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.UnitTesting
{
	/// <summary>What the user is told about projects made for VSTest; how to change them is in the online manual.</summary>
	static class VsTestNotice
	{
		public const string HelpUrl = "https://opendevelop.net/manual/unit-testing#microsoft-testing-platform";

		/// <summary>The notice that names these projects, or null when there are none.</summary>
		public static string GetText(IReadOnlyCollection<string> projectNames)
			=> projectNames.Count == 0 ? null
				: string.Format(SD.ResourceService.GetString("ICSharpCode.UnitTesting.VsTestNotSupported"), string.Join(", ", projectNames));
	}
}
