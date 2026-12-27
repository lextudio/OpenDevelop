using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.GitHubAddIn.Services;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the GitHub add-in does without its windows.</summary>
public sealed class GitHubAddInTests
{
	static CancellationToken Cancellation => TestContext.Current.CancellationToken;

	[Theory]
	[InlineData("ada/Engine", "ada/Engine", null)]
	[InlineData(" https://github.com/ada/Engine.git ", "ada/Engine", null)]
	[InlineData("github.com/ada/Engine.Core/", "ada/Engine.Core", null)]
	[InlineData("https://github.com/ada/Engine/tree/feature/a%20b?tab=readme", "ada/Engine", "feature/a b")]
	[InlineData("git@github.com:ada/Engine.git", "ada/Engine", null)]
	[InlineData("ssh://git@github.com/ada/.github", "ada/.github", null)]
	public void AddressesAreUnderstood(string text, string fullName, string? branch)
	{
		var address = RepositoryAddress.Parse(text);
		Assert.Equal((fullName, branch), (address?.FullName, address?.Branch));
		Assert.Equal("https://github.com/" + fullName, address!.CloneAddress);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("ada")]
	[InlineData("ada/..")]
	[InlineData("-u/x")]
	[InlineData("ada/-x")]
	[InlineData("ada/Engine/tree/--upload-pack=x")]
	[InlineData("https://example.com/ada/Engine")]
	[InlineData("https://github.com/ada/Engine/issues/1")]
	public void OtherTextsAreNoAddresses(string? text) => Assert.Null(RepositoryAddress.Parse(text));

	[Fact]
	public void ProgressIsReadFromTheWordsOfGit()
	{
		Assert.Equal(new CloneProgress("Receiving objects", 0.45), CloneRun.ParseProgress("Receiving objects:  45% (9/20), 1.2 MiB | 3 MiB/s"));
		Assert.Equal(new CloneProgress("Compressing objects", 1), CloneRun.ParseProgress("remote: Compressing objects: 100% (7/7), done."));
		Assert.Null(CloneRun.ParseProgress("Cloning into 'Engine'..."));
	}

	[Fact]
	public async Task SignInWaitsForTheUserAndSlowsDown()
	{
		var time = new QuickTime();
		var server = new Server(
			"""{"device_code":"d","user_code":"AB-CD","verification_uri":"https://github.com/login/device","expires_in":899,"interval":5}""",
			"""{"error":"authorization_pending"}""", """{"error":"slow_down","interval":12}""", """{"access_token":"a","expires_in":28800,"refresh_token":"r"}""");
		var flow = FlowOf(server, time);
		var code = await flow.StartAsync(Cancellation);
		Assert.Equal(("AB-CD", "https://github.com/login/device"), (code.UserCode, code.VerificationUri));
		var tokens = await flow.WaitAsync(code, Cancellation);
		Assert.Equal(new Tokens("a", time.GetUtcNow().AddSeconds(28800), "r"), tokens);
		Assert.Equal([5, 5, 12], time.Waits);
		Assert.All(server.Requests, request => Assert.Contains("client_id=the-app", request.Body));
	}

	[Fact]
	public async Task RefusedSignInGivesNoTokenAndOtherProblemsTheirReason()
	{
		var code = new DeviceCode("d", "u", "v", 900, 1);
		Assert.Null(await FlowOf(new Server("""{"error":"access_denied"}"""), new QuickTime()).WaitAsync(code, Cancellation));
		var problem = await Assert.ThrowsAsync<GitHubException>(() => FlowOf(new Server("""{"error":"expired_token","error_description":"Too late."}"""), new QuickTime()).WaitAsync(code, Cancellation));
		Assert.Equal("Too late.", problem.Message);
	}

	[Fact]
	public async Task EndedTokenIsReplacedOnceAndKept()
	{
		var time = new QuickTime();
		var server = new Server("""{"access_token":"new","expires_in":28800,"refresh_token":"r2"}""");
		var store = new Store();
		await new TokenKeeper(store, FlowOf(server, time), time).KeepAsync(new Tokens("old", time.GetUtcNow().AddMinutes(1), "r1"));

		var keeper = new TokenKeeper(store, FlowOf(server, time), time);
		Assert.Equal(["new", "new"], await Task.WhenAll(keeper.GetTokenAsync(Cancellation), keeper.GetTokenAsync(Cancellation)));
		Assert.Contains("refresh_token=r1", Assert.Single(server.Requests).Body);
		Assert.Equal("new", await new TokenKeeper(store, FlowOf(server, time), time).GetTokenAsync(Cancellation));

		await keeper.KeepAsync(null);
		Assert.Empty(store.Values);
		Assert.Null(await keeper.GetTokenAsync(Cancellation));
	}

	[Theory]
	[InlineData("bad_refresh_token")]
	[InlineData("incorrect_client_credentials")]
	public async Task EndedSignInIsForgotten(string error)
	{
		var time = new QuickTime();
		var store = new Store();
		var keeper = new TokenKeeper(store, FlowOf(new Server($$"""{"error":"{{error}}"}"""), time), time);
		await keeper.KeepAsync(new Tokens("old", time.GetUtcNow(), "r1"));
		Assert.Null(await keeper.GetTokenAsync(Cancellation));
		Assert.Empty(store.Values);
	}

	[Fact]
	public async Task RepositoriesOfAllListsAreMergedNewestFirst()
	{
		static string Repository(string name, int day) => $$"""{"name":"{{name.Split('/')[1]}}","full_name":"{{name}}","owner":{"login":"{{name.Split('/')[0]}}"},"private":false,"html_url":"x","pushed_at":"2026-01-{{day:00}}T00:00:00Z"}""";
		var server = new Server(request => request.RequestUri!.PathAndQuery switch {
			"/user/repos?sort=pushed&per_page=100&page=1" => "[" + string.Join(",", Enumerable.Range(0, 100).Select(number => Repository("ada/r" + number, 1))) + "]",
			"/user/repos?sort=pushed&per_page=100&page=2" => "[" + Repository("ada/last", 2) + "]",
			"/users/ada/repos?sort=pushed&per_page=100&page=1" => "[" + Repository("ADA/last", 2) + "]",
			"/user/installations?per_page=100&page=1" => """{"installations":[{"id":7}]}""",
			"/user/installations/7/repositories?per_page=100&page=1" => """{"repositories":[""" + Repository("analytical/engine", 3) + "]}",
			_ => throw new InvalidOperationException(request.RequestUri.PathAndQuery),
		});
		var found = await ApiOf(server).GetRepositoriesAsync("ada", Cancellation);
		Assert.Equal(102, found.Count);
		Assert.Equal(["analytical/engine", "ada/last"], found.Take(2).Select(repository => repository.FullName));
		Assert.All(server.Requests, request => Assert.Equal("Bearer t", request.Authorization));
	}

	[Fact]
	public async Task ProblemsOfGitHubSayTheirReason()
	{
		var server = new Server("""{"message":"Bad credentials"}""") { Status = HttpStatusCode.Unauthorized };
		var problem = await Assert.ThrowsAsync<GitHubException>(() => ApiOf(server).GetAccountAsync(Cancellation));
		Assert.Equal(("Bad credentials", HttpStatusCode.Unauthorized), (problem.Message, problem.Status));
	}

	[Fact]
	public async Task FailedCloneSaysWhyAndLeavesNothing()
	{
		string git = GitStatusService.FindGit() ?? "";
		Assert.SkipWhen(git.Length == 0, "git is not installed.");
		string root = Directory.CreateTempSubdirectory("od-github-").FullName;
		try {
			// A proxy that nobody serves: git fails at once and nothing leaves this computer.
			string folder = Path.Combine(root, "ada", "Engine");
			var problem = await Assert.ThrowsAsync<GitHubException>(() => CloneRun.RunAsync(new WithoutNetwork(), git, new RepositoryAddress("ada", "Engine"), folder, "secret", _ => { }, Cancellation));
			Assert.Contains("github.com", problem.Message);
			Assert.DoesNotContain("secret", problem.Message);
			Assert.False(Directory.Exists(Path.GetDirectoryName(folder)));

			Directory.CreateDirectory(folder);
			// What a clone that was stopped may leave is no repository.
			Directory.CreateDirectory(Path.Combine(folder, ".git", "objects", "pack"));
			Assert.False(CloneRun.IsRepository(folder));
			File.WriteAllText(Path.Combine(folder, "mine.txt"), "");
			await Assert.ThrowsAsync<GitHubException>(() => CloneRun.RunAsync(new WithoutNetwork(), git, new RepositoryAddress("ada", "Engine"), folder, null, _ => { }, Cancellation));
			Assert.True(File.Exists(Path.Combine(folder, "mine.txt")));
		} finally {
			Directory.Delete(root, true);
		}
	}

	sealed class WithoutNetwork : IProgramProcessStarter
	{
		public IProgramProcess Start(ProgramProcessStart start)
		{
			Assert.DoesNotContain(start.Arguments, argument => argument.Contains("secret"));
			var environment = new Dictionary<string, string>(start.Environment!) { ["https_proxy"] = "http://127.0.0.1:9", ["HTTPS_PROXY"] = "http://127.0.0.1:9" };
			return ChildProcessStarter.Instance.Start(new ProgramProcessStart {
				Executable = start.Executable, Arguments = start.Arguments, WorkingDirectory = start.WorkingDirectory, Environment = environment, RedirectInput = start.RedirectInput, Output = start.Output,
			});
		}
	}

	static DeviceFlow FlowOf(Server server, TimeProvider time) => new(new HttpClient(server), "the-app", new Uri("https://github.test/"), time);

	static GitHubApi ApiOf(Server server) => new(new HttpClient(server), () => new Uri("https://api.github.test/"), _ => Task.FromResult<string?>("t"));

	sealed class Store : ISecretStore
	{
		public Dictionary<string, string> Values { get; } = [];
		public string? Read(string name) => Values.GetValueOrDefault(name);
		public bool Write(string name, string value)
		{
			Values[name] = value;
			return true;
		}
		public void Delete(string name) => Values.Remove(name);
	}

	/// <summary>Answers with these texts, one after the other.</summary>
	sealed class Server(Func<HttpRequestMessage, string> answer) : HttpMessageHandler
	{
		public Server(params string[] answers) : this(new Queue<string>(answers)) { }
		Server(Queue<string> answers) : this(_ => answers.Dequeue()) { }

		public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
		public List<(string Body, string? Authorization)> Requests { get; } = [];

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
			lock (Requests) {
				Requests.Add((body, request.Headers.Authorization?.ToString()));
				return new HttpResponseMessage(Status) { Content = new StringContent(answer(request)) };
			}
		}
	}

	/// <summary>Waits end at once, and are written down.</summary>
	sealed class QuickTime : TimeProvider
	{
		DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
		public List<double> Waits { get; } = [];
		public override DateTimeOffset GetUtcNow() => now;
		public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
		{
			Waits.Add(dueTime.TotalSeconds);
			now += dueTime;
			return System.CreateTimer(callback, state, TimeSpan.Zero, period);
		}
	}
}
