using ICSharpCode.SharpDevelop.Project.Publishing;
using ICSharpCode.Publishing;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ProjectPublishingTests
{
	[Theory]
	[InlineData("com.example.app", false, true)]
	[InlineData("com.my-company.app", false, true)]
	[InlineData("com.my-company.app", true, false)]
	[InlineData("com.example.1app", true, false)]
	[InlineData("App", false, false)]
	[InlineData("com.example.", false, false)]
	public void AnApplicationIdFollowsTheSystemsRules(string id, bool isAndroid, bool isGood) => Assert.Equal(isGood, PublishFields.IsApplicationId(id, isAndroid));

	[Theory]
	[InlineData("My App", "com.example.myapp")]
	[InlineData("2048", "com.example.app2048")]
	[InlineData("\u5e94\u7528", "com.example.app")]
	public void AProposedIdIsGoodEverywhere(string name, string id)
	{
		Assert.Equal(id, PublishFields.SuggestId(name, "com.example"));
		Assert.True(PublishFields.IsApplicationId(id, isAndroid: true));
	}

	[Theory]
	[InlineData("1.2.0-beta.1", true)]
	[InlineData("1.0", true)]
	[InlineData("v1", false)]
	public void AVersionIsChecked(string text, bool isGood) => Assert.Equal(isGood, PublishFields.IsVersion(text));

	[Fact]
	public void APropertyKeepsItsTextInMSBuild() => Assert.Equal("-p:MsixPublisher=CN=Cut%3B Paste%2C O=100%25", PublishRun.Property("MsixPublisher", "CN=Cut; Paste, O=100%"));

	[Fact]
	public async Task TheResultNeverReplacesAnother()
	{
		var work = Directory.CreateTempSubdirectory("opendevelop-test-");
		try {
			string folder = work.CreateSubdirectory("out").FullName;
			IReadOnlyList<string> command = Array.Empty<string>();
			var run = new PublishRun("/work/App.csproj", new PublishValues(new Dictionary<string, string>()), folder, work.CreateSubdirectory("work").FullName, _ => { }, (arguments, _) => {
				command = arguments;
				return Task.FromResult(0);
			});
			string output = await run.PublishAsync("net10.0-browser", null, Array.Empty<string>());
			Assert.Equal(new[] { "publish", "/work/App.csproj", "-c", "Release", "-f", "net10.0-browser" }, command.Take(6));
			for (int i = 0; i < 2; i++) {
				string page = Path.Combine(output, "wwwroot");
				File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(page, "_framework")).FullName, "app.wasm"), "");
				string made = run.MoveToFolder(page, "App-web");
				Assert.Equal(i == 0 ? "App-web" : "App-web 2", Path.GetFileName(made));
				Assert.True(File.Exists(Path.Combine(made, "_framework", "app.wasm")));
				Directory.Delete(page, true);
			}
		} finally {
			work.Delete(true);
		}
	}

	[Fact]
	public void AFailedBuildIsTold()
	{
		var run = new PublishRun("/work/App.csproj", new PublishValues(new Dictionary<string, string>()), Path.GetTempPath(), Path.GetTempPath(), _ => { }, (_, _) => Task.FromResult(1));
		Assert.ThrowsAsync<PublishException>(() => run.PublishAsync("net10.0", "win-x64", Array.Empty<string>())).GetAwaiter().GetResult();
	}

	[Fact]
	public void OpenAvalonRunsOnAllSystemsAlsoWithTheFrameworkForWindows()
	{
		Assert.Equal("net10.0", DotNetPublishProvider.FindDesktop(new[] { "net10.0-windows", "net10.0" }));
		Assert.Equal("net11.0-windows", DotNetPublishProvider.FindDesktop(new[] { "net10.0-android", "net11.0-windows" }));
		Assert.Null(DotNetPublishProvider.FindDesktop(new[] { "net10.0-android" }));
	}
}
