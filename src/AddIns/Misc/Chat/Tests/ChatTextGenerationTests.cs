using OpenDevelop.Chat.Providers;
using Xunit;

namespace OpenDevelop.Chat.Tests;

public sealed class ChatTextGenerationTests : IDisposable
{
	readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-oneshot-").FullName;

	public void Dispose() => Directory.Delete(directory, recursive: true);

	string LogPath => Path.Combine(directory, "log");

	// LOG in the body is a file for the calls.
	string Script(string body)
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake agent is a POSIX shell script.");
		var path = Path.Combine(directory, "agent");
		File.WriteAllText(path, "#!/bin/bash\n" + body.Replace("LOG", LogPath));
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		return path;
	}

	static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task ClaudeGetsThePromptOnItsInputAndNoTools()
	{
		var claude = new ClaudeCodeSessionProvider(Script("""
			printf '[%s]' "$@" > 'LOG'
			cat >> 'LOG'
			echo '{"result":"Öffnen","is_error":false,"usage":{"input_tokens":2,"cache_creation_input_tokens":800,"cache_read_input_tokens":40,"output_tokens":7}}'
			"""), directory);

		var result = await claude.GenerateTextAsync(new TextGenerationRequest("Translate.", "Ouvrir é"), null, Token);

		Assert.Equal(new TextGenerationResult("Öffnen", 842, 7), result);
		var call = await File.ReadAllTextAsync(LogPath, Token);
		Assert.Contains("[--safe-mode][--tools][]", call);
		Assert.Contains("[--model][haiku][--system-prompt][Translate.]", call);
		Assert.EndsWith("Ouvrir é", call);
	}

	[Fact]
	public void AnErrorOfClaudeIsNotAnAnswer()
		=> Assert.Equal("Usage limit reached", Assert.Throws<InvalidOperationException>(
			() => ClaudeCodeSessionProvider.ParseTextResult("""{"is_error":true,"result":"Usage limit reached"}""")).Message);

	[Fact]
	public async Task OpenCodeReportsItsUsageAndDeletesTheSession()
	{
		var openCode = new OpenCodeSessionProvider(Script("""
			echo "$@" | head -1 | sed 's/ --data / /; s/ --format.*//' >> 'LOG'
			case "$1 $2 $3" in
			  run*) echo '{"type":"text","sessionID":"ses_1","part":{"id":"p","type":"text","text":"Öffnen"}}' ;;
			  "api post"*) echo '{"data":{"id":"ses_1","permissions":[{"action":"*","resource":"*","effect":"deny"}]}}' ;;
			  "api get"*) echo '{"data":{"id":"ses_1","tokens":{"input":100,"output":5,"reasoning":3,"cache":{"read":20,"write":0}}}}' ;;
			esac
			"""));

		var result = await openCode.GenerateTextAsync(new TextGenerationRequest("Translate.", "Open"), "a/b", Token);

		Assert.Equal(new TextGenerationResult("Öffnen", 120, 8), result);
		string[] calls = await File.ReadAllLinesAsync(LogPath, Token);
		Assert.StartsWith("api post /api/session {\"location\":", calls[0]);
		Assert.EndsWith("\"permissions\":[{\"action\":\"*\",\"resource\":\"*\",\"effect\":\"deny\"}]}", calls[0]);
		Assert.Equal(new[] { "run --session ses_1 -m a/b", "api get /api/session/ses_1", "session delete ses_1" }, calls.Skip(1));
	}

	[Fact]
	public async Task OpenCodeIsNotAskedWhenItCouldUseTools()
	{
		var openCode = new OpenCodeSessionProvider(Script("""
			echo "$1 $2 $3" >> 'LOG'; echo '{"data":{"id":"ses_1"}}'
			"""));
		await Assert.ThrowsAsync<InvalidOperationException>(() => openCode.GenerateTextAsync(new TextGenerationRequest("", "Open"), null, Token));
		Assert.Equal(new[] { "api post /api/session", "session delete ses_1" }, await File.ReadAllLinesAsync(LogPath, Token));
	}

	[Fact]
	public async Task AProcessThatDoesNotReadItsInput_EndsAtTheLimit()
	{
		string agent = Script("echo $$ > 'LOG'; exec sleep 60");
		await Assert.ThrowsAsync<TimeoutException>(() => ChatProcessRunner.RunAsync(agent, Array.Empty<string>(), directory, TimeSpan.FromSeconds(2), Token, new string('x', 1_000_000)));
		Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(int.Parse(File.ReadAllText(LogPath))));
	}

	[Fact]
	public async Task OpenCodeGivesTheProvidersOwnMessage()
	{
		var openCode = new OpenCodeSessionProvider(Script("""
			[ "$1" = api ] && echo '{"data":{"id":"ses_1","permissions":[{"action":"*","resource":"*","effect":"deny"}]}}' && exit
			[ "$1" = run ] && echo '{"type":"error","sessionID":"ses_1","error":{"type":"provider.quota","message":"Free usage limit reached."}}' && exit 1
			"""));

		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => openCode.GenerateTextAsync(new TextGenerationRequest("", "Open"), null, Token));
		Assert.Equal("Free usage limit reached.", error.Message);
	}

	[Theory]
	[InlineData("""printf '{"method":"item/agentMessage/delta","params":{"threadId":"t","delta":"Öffnen"}}\n'""", "Öffnen")]
	[InlineData("""printf '{"method":"error","params":{"threadId":"t","willRetry":false,"error":{"message":"Out of credits."}}}\n'""", null)]
	public async Task CodexAnswersWithTheRequestsInstructions(string reply, string? expected)
	{
		var codex = new CodexSessionProvider(Script("""
			while IFS= read -r line; do
			  echo "$line" >> 'LOG'
			  case "$line" in
			    *'"method":"initialize"'*) printf '{"id":1,"result":{}}\n' ;;
			    *'"method":"thread/start"'*) printf '{"id":2,"result":{"thread":{"id":"t"}}}\n' ;;
			    *'"method":"turn/start"'*)
			      printf '{"id":3,"result":{"turn":{"id":"u"}}}\n'
			      EVENT
			      printf '{"method":"thread/tokenUsage/updated","params":{"threadId":"t","tokenUsage":{"total":{"inputTokens":90,"outputTokens":4}}}}\n'
			      printf '{"method":"turn/completed","params":{"threadId":"t","turn":{"id":"u"}}}\n' ;;
			  esac
			done
			""".Replace("EVENT", reply)));
		var generate = codex.GenerateTextAsync(new TextGenerationRequest("Translate.", "Open"), null, Token);

		if (expected == null) {
			Assert.Equal("Out of credits.", (await Assert.ThrowsAsync<InvalidOperationException>(() => generate)).Message);
			return;
		}
		Assert.Equal(new TextGenerationResult(expected, 90, 4), await generate);
		Assert.Contains("\"baseInstructions\":\"Translate.\"", await File.ReadAllTextAsync(LogPath, Token));
	}
}
