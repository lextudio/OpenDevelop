using System;
using System.IO;
using System.Reflection;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class ApplicationRootPathTests
{
	[Fact]
	public void Finds_nearest_payload_and_reports_missing_resources()
	{
		var method = Assembly.Load("OpenDevelop").GetType("ICSharpCode.SharpDevelop.Startup.SharpDevelopMain", throwOnError: true)!
			.GetMethod("FindApplicationRootPath", BindingFlags.NonPublic | BindingFlags.Static)!;
		var root = Directory.CreateTempSubdirectory("opendevelop-root-test-");
		try {
			var nested = Directory.CreateDirectory(Path.Combine(root.FullName, "bin", "child"));
			var error = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, new object[] { nested.FullName }));
			var missing = Assert.IsType<DirectoryNotFoundException>(error.InnerException);
			Assert.Contains("data/resources/languages/LanguageDefinition.xml", missing.Message);
			Assert.Contains(nested.FullName, missing.Message);

			var languages = Directory.CreateDirectory(Path.Combine(root.FullName, "data", "resources", "languages"));
			File.WriteAllText(Path.Combine(languages.FullName, "LanguageDefinition.xml"), "<languages/>");
			Assert.Equal(root.FullName, method.Invoke(null, new object[] { nested.FullName }));

			var nearerLanguages = Directory.CreateDirectory(Path.Combine(root.FullName, "bin", "data", "resources", "languages"));
			File.WriteAllText(Path.Combine(nearerLanguages.FullName, "LanguageDefinition.xml"), "<languages/>");
			Assert.Equal(Path.Combine(root.FullName, "bin"), method.Invoke(null, new object[] { nested.FullName }));
		} finally {
			root.Delete(recursive: true);
		}
	}
}
