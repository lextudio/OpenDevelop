#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// The conditional-compilation symbols the .NET SDK derives from a project's target framework and platform: NET, NET8_0,
	/// NET6_0_OR_GREATER, WINDOWS, IOS17_0 and the like. The SDK adds them in targets (AddImplicitDefineConstants of
	/// Microsoft.NET.Sdk.BeforeCommon.targets) that run only in a build, so an evaluated project's DefineConstants lacks them
	/// and its <c>#if NET8_0_OR_GREATER</c> code would be analysed as switched off. This is the same derivation from the
	/// same evaluated properties and items.
	/// </summary>
	public static class ImplicitDefineConstants
	{
		/// <param name="property">An evaluated property.</param>
		/// <param name="items">The evaluated items of a type: the include and its metadata reader.</param>
		public static IReadOnlyList<string> Get(Func<string, string?> property, Func<string, IEnumerable<(string Include, Func<string, string?> Metadata)>> items)
		{
			string identifier = property("TargetFrameworkIdentifier")?.Trim() ?? "";
			if (!IsTrue(property("UsingMicrosoftNETSdk")) || IsTrue(property("DisableImplicitFrameworkDefines"))
			    || identifier.Length == 0 || identifier == ".NETPortable"
			    || Parse(property("TargetFrameworkVersion")) is not { } version)
				return Array.Empty<string>();

			var symbols = new List<string>();
			bool core = identifier == ".NETCoreApp", framework = identifier == ".NETFramework";
			bool net5 = core && version >= new Version(5, 0, 0, 0);
			string upper = identifier.Replace(".", "").ToUpperInvariant();
			string prefix = net5 || framework ? "NET" : upper;
			string Digits(string text) => text.Replace(".", framework ? "" : "_");

			symbols.Add(net5 ? "NET" : upper);
			symbols.Add(prefix + Digits(property("TargetFrameworkVersion")!.Trim().TrimStart('v', 'V')));
			if (net5)
				symbols.Add(upper);

			// SDK 11 lists the versions to define apart from the ones it can still build for.
			var known = framework ? items("SupportedNETFrameworkTargetFramework")
				: identifier == ".NETStandard" ? items("SupportedNETStandardTargetFramework")
				: core ? items("_NETCoreAppVersionsForDefines").Concat(items("SupportedNETCoreAppTargetFramework"))
				: Enumerable.Empty<(string Include, Func<string, string?> Metadata)>();
			foreach (var (include, _) in known) {
				int at = include.IndexOf("Version=v", StringComparison.OrdinalIgnoreCase);
				string text = at < 0 ? "" : include.Substring(at + "Version=v".Length);
				if (Parse(text) is { } older && older <= version)
					symbols.Add((core && older < new Version(5, 0, 0, 0) ? "NETCOREAPP" : prefix) + Digits(text) + "_OR_GREATER");
			}

			string platform = property("TargetPlatformIdentifier")?.Trim().ToUpperInvariant() ?? "";
			if (net5 && platform.Length > 0) {
				string platformVersion = property("TargetPlatformVersion")?.Trim() ?? "";
				string effective = property("EffectiveTargetPlatformVersion")?.Trim() is { Length: > 0 } value ? value : platformVersion;
				symbols.Add(platform);
				symbols.Add(platform + effective.Replace('.', '_'));
				if (IsTrue(property("IncludeWindowsSDKRefFrameworkReferences")) && IsTrue(property("_TargetPlatformVersionUsesCsWinRT3")))
					symbols.Add("CSWINRT3_0");
				if (Parse(platformVersion) is { } target)
					foreach (var (include, metadata) in items("SdkSupportedTargetPlatformVersion")) {
						string text = metadata("NormalizedSupportedTargetPlatformVersion") is { Length: > 0 } normalized ? normalized : include;
						if (Parse(text) is { } older && older <= target)
							symbols.Add(platform + text.Replace('.', '_') + "_OR_GREATER");
					}
			}
			return symbols.Distinct(StringComparer.Ordinal).ToArray();
		}

		static bool IsTrue(string? value) => string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

		// As MSBuild compares versions: parts that are not given are zero.
		static Version? Parse(string? text)
		{
			text = text?.Trim().TrimStart('v', 'V') ?? "";
			if (!text.Contains('.'))
				text += ".0";
			return Version.TryParse(text, out var version)
				? new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision))
				: null;
		}
	}
}
