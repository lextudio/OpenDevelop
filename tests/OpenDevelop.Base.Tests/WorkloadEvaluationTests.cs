using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The IDE's own evaluation has no workload SDKs, so an iOS or Android project's implicit usings and symbols come from the
/// dotnet process that resolves its references.
/// </summary>
public sealed class WorkloadEvaluationTests
{
	const string Json = """
		{ "Properties": { "DefineConstants": "__IOS__;DEBUG", "NoWarn": "1701", "TargetPlatformVersion": "27.2", "EffectiveTargetPlatformVersion": "" },
		  "Items": {
		    "ReferencePath": [ { "Identity": "/a.dll" } ],
		    "Using": [ { "Identity": "UIKit" }, { "Identity": "Android.OS.Bundle", "Alias": "Bundle" }, { "Identity": "System.Math", "Static": "true" } ],
		    "SdkSupportedTargetPlatformVersion": [ { "Identity": "15.0" } ] } }
		""";

	[Theory]
	[InlineData("net11.0-ios27.2", true)]
	[InlineData("net11.0-android", true)]
	[InlineData("net11.0-MacCatalyst18.0", true)]
	[InlineData("net11.0-windows10.0.19041.0", false)]
	[InlineData("net11.0-desktop", false)]
	[InlineData("net11.0", false)]
	[InlineData(null, false)]
	public void OnlyPlatformsOfAWorkloadNeedIt(string targetFramework, bool expected)
		=> Assert.Equal(expected, WorkloadEvaluation.IsWorkloadFramework(targetFramework));

	[Fact]
	public void ReportedValuesReplaceTheIdesOwn_AndOthersStay()
	{
		var evaluation = WorkloadEvaluation.Parse(Json);
		var property = evaluation.Over(name => "own " + name);
		var items = evaluation.Over(type => new[] { ("Own", (Func<string, string>)(_ => null)) });

		Assert.Equal("__IOS__;DEBUG", property("DefineConstants"));
		Assert.Equal("own LangVersion", property("LangVersion"));
		Assert.Equal(new[] { "global::UIKit", "Bundle = global::Android.OS.Bundle", "static global::System.Math" },
			LanguageServiceProjectSnapshotFactory.GlobalUsingDirectives(items("Using").Select(item => (item.Include, item.Metadata("Alias"), item.Metadata("Static")))));
		Assert.Equal("Own", items("Compile").Single().Include);
	}

	[Fact]
	public void ItSurvivesTheReferenceCache()
	{
		var copy = System.Text.Json.JsonSerializer.Deserialize<WorkloadEvaluation>(System.Text.Json.JsonSerializer.Serialize(WorkloadEvaluation.Parse(Json)));

		Assert.Equal("27.2", copy.Properties["TargetPlatformVersion"]);
		Assert.Equal("Bundle", copy.Items["Using"][1].Metadata["Alias"]);
	}

	[Theory]
	[InlineData("net11.0-ios27.2", "ios-arm64")]
	[InlineData("net11.0-ios", "ios-arm64")]
	[InlineData("net11.0", null)]
	[InlineData("net11.0-android", null)]
	public void TheRestoredRuntimeIdentifierIsReadFromTheAssetsFile(string targetFramework, string expected)
	{
		string file = Path.GetTempFileName();
		try {
			File.WriteAllText(file, """{ "version": 3, "targets": { "net11.0-ios27.2": {}, "net11.0-ios27.2/ios-arm64": {} } }""");
			Assert.Equal(expected, WorkloadEvaluation.RestoredRuntimeIdentifier(file, targetFramework));
		} finally {
			File.Delete(file);
		}
	}

	[Fact]
	public void AMissingAssetsFileHasNone()
		=> Assert.Null(WorkloadEvaluation.RestoredRuntimeIdentifier(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), "net11.0-ios"));
}
