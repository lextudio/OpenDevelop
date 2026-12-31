#nullable enable
using ICSharpCode.PackageManagement;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The lines are those of dotnet restore 11.0.101.
public class RestoreLogTests
{
	const string Hash = "U82mHQSKaIk+lpSVCbWYKNavmNH1i5xrExDEquU1i6I5pV6UMOqRnJRSlKO3cMPfcpp0RgDY+8jUXHdQ4IfXvw==";
	const string English = "         Installed Newtonsoft.Json 9.0.1 from /tmp/My Feed 2.0/x to /tmp/p/newtonsoft.json/9.0.1 with content hash " + Hash + ".";

	[Theory]
	[InlineData(English, "Newtonsoft.Json 9.0.1")]
	[InlineData("Newtonsoft.Json 9.0.1 von /tmp/feed zum /tmp/p/newtonsoft.json/9.0.1 mit Inhaltshash \"" + Hash + "\" installiert.", "Newtonsoft.Json 9.0.1")]
	[InlineData("已使用内容哈希 " + Hash + " 从 /tmp/My Feed 2.0/x 到 /tmp/p/newtonsoft.json/9.0.1 安装 Newtonsoft.Json 9.0.1。", "Newtonsoft.Json 9.0.1")]
	[InlineData("コンテンツ ハッシュ " + Hash + " を使用して、 /tmp/feed から /tmp/p/newtonsoft.json/9.0.1 に Newtonsoft.Json 9.0.1をインストールしました。", "Newtonsoft.Json 9.0.1")]
	[InlineData(@"Installed Polly 8.0.0-beta.1 from https://api.nuget.org/v3/index.json to C:\Users\me\.nuget\packages\polly\8.0.0-beta.1 with content hash " + Hash + ".", "Polly 8.0.0-beta.1")]
	[InlineData("Restored /tmp/App 1.0/App.csproj (in 45 ms).", null)]
	[InlineData("", null)]
	public void ThePackageIsFoundInEachLanguage(string line, string? package) => Assert.Equal(package, RestoreLog.FindPackage(line));

	[Fact]
	public void TheLogIsReadWhileItIsWritten()
	{
		var packages = new List<string>();
		string file;
		using (var log = new RestoreLog(packages.Add)) {
			log.Read(); // not there yet
			file = log.Argument[(log.Argument.IndexOf("logfile=") + "logfile=".Length)..];
			File.WriteAllText(file, "正在还原\n" + English + "\n" + English[..50]);
			log.Read();
			log.Read();
			Assert.Equal(["Newtonsoft.Json 9.0.1"], packages);
			File.AppendAllText(file, English[50..] + "\n");
			log.Read();
			Assert.Equal(2, packages.Count);
		}
		Assert.False(File.Exists(file));
	}
}
