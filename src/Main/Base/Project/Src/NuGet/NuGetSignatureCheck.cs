// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.NuGet
{
	/// <summary>
	/// The user's choice to restore NuGet packages without a check of their signatures. Without it the SDK decides. .NET on Android cannot build
	/// the chain of an expired certificate, so packages that their authors signed fail there.
	/// </summary>
	public static class NuGetSignatureCheck
	{
		/// <summary>NuGet's own switch.</summary>
		public const string VariableName = "DOTNET_NUGET_SIGNATURE_VERIFICATION";

		const string PropertyName = "PackageManagement.SkipSignatureCheck";

		static readonly string inherited;

		// With an initializer instead, the field could get its value after Apply has changed the variable.
		static NuGetSignatureCheck() => inherited = Environment.GetEnvironmentVariable(VariableName);

		/// <summary>NuGet has no way to turn the check off on Windows.</summary>
		public static bool CanBeSkipped => !OperatingSystem.IsWindows();

		public static bool IsSkipped {
			get => PropertyService.Get(PropertyName, false);
			set {
				PropertyService.Set(PropertyName, value);
				Apply();
			}
		}

		/// <summary>Sets the variable for this process, in which SDKs are restored, and so for every build, restore and terminal it starts.</summary>
		public static void Apply() => Environment.SetEnvironmentVariable(VariableName, IsSkipped ? "false" : inherited);
	}
}
