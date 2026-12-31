using System.Text.Json;
using OpenDevelop.Chat.Providers;
using OpenDevelop.Chat.Sessions;
using OpenDevelop.Chat.ViewModels;
using Xunit;

namespace OpenDevelop.Chat.Tests;

public sealed class ChatSessionProviderTests
{
	[Fact]
	public void OpenCodeSessionListMapsTheCliShape()
	{
		const string json = """
		[
		  {
		    "id": "ses_123",
		    "title": "Fix the build",
		    "created": 1700000000000,
		    "updated": 1700000001000,
		    "projectId": "project_1",
		    "directory": "/repo"
		  }
		]
		""";

		var session = Assert.Single(OpenCodeSessionProvider.ParseSessionList(json, "opencode", "/fallback"));

		Assert.Equal("opencode", session.Reference.ProviderId);
		Assert.Equal("ses_123", session.Reference.SessionId);
		Assert.Equal("/repo", session.Reference.WorkspaceDirectory);
		Assert.Equal("project_1", session.Reference.ProjectId);
		Assert.Equal("Fix the build", session.Title);
		Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000000000), session.CreatedAt);
		Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000001000), session.UpdatedAt);
	}

	[Fact]
	public void OpenCodeApiSessionListMapsProjectAndDirectory()
	{
		const string json = """
		{
		  "data": [
		    {
		      "id": "ses_api",
		      "projectID": "project_api",
		      "title": "Cross-project session",
		      "time": { "created": 1700000000000, "updated": 1700000100000 },
		      "location": { "directory": "/repo/api" }
		    }
		  ],
		  "cursor": { "next": null, "previous": null }
		}
		""";

		var session = Assert.Single(OpenCodeSessionProvider.ParseApiSessionList(json, "/fallback"));

		Assert.Equal("ses_api", session.Reference.SessionId);
		Assert.Equal("project_api", session.Reference.ProjectId);
		Assert.Equal("/repo/api", session.Reference.WorkspaceDirectory);
		Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1700000100000), session.UpdatedAt);
	}

	[Fact]
	public void OpenCodeSessionListUsesTheWorkspaceWhenTheItemHasNoDirectory()
	{
		const string json = """[{"id":"ses_123","title":null}]""";

		var session = Assert.Single(OpenCodeSessionProvider.ParseSessionList(json, "opencode", "/fallback"));

		Assert.Equal("/fallback", session.Reference.WorkspaceDirectory);
		Assert.Equal("(untitled session)", session.Title);
	}

	[Fact]
	public void OpenCodeTranscriptMapsTextAndToolCalls()
	{
		const string json = """
		{
		  "info": {
		    "id": "ses_123",
		    "projectID": "project_1",
		    "title": "Fix the build",
		    "time": { "created": 1700000000000, "updated": 1700000001000 },
		    "location": { "directory": "/repo" }
		  },
		  "messages": [
		    {
		      "id": "msg_user",
		      "type": "user",
		      "time": { "created": 1700000000000 },
		      "text": "Please fix the build."
		    },
		    {
		      "id": "msg_assistant",
		      "type": "assistant",
		      "time": { "created": 1700000000500 },
		      "content": [
		        { "type": "text", "text": "I will inspect it." },
		        {
		          "type": "tool",
		          "id": "call_1",
		          "name": "bash",
		          "state": {
		            "status": "completed",
		            "input": { "command": "dotnet build" },
		            "content": [ { "type": "text", "text": "Build succeeded." } ]
		          }
		        }
		      ]
		    }
		  ]
		}
		""";

		var reference = new ChatSessionReference("opencode", "ses_123", "/repo");
		var transcript = OpenCodeSessionProvider.ParseTranscript(json, reference);

		Assert.Equal("project_1", transcript.Session.Reference.ProjectId);
		Assert.Equal("Fix the build", transcript.Session.Title);
		Assert.Equal(2, transcript.Messages.Count);
		Assert.Equal(ChatMessageRole.User, transcript.Messages[0].Role);
		Assert.Equal("Please fix the build.", transcript.Messages[0].Text);
		Assert.Equal(ChatMessageRole.Assistant, transcript.Messages[1].Role);
		Assert.Equal("I will inspect it.", transcript.Messages[1].Text);
		var tool = Assert.Single(transcript.Messages[1].ToolCalls!);
		Assert.Equal("bash", tool.Name);
		Assert.Equal("completed", tool.Status);
		Assert.Contains("dotnet build", tool.Input);
		Assert.Equal("Build succeeded.", tool.Output);
	}

	[Fact]
	public async Task OpenCodeCliListsLocalSessionsWhenIntegrationIsEnabled()
	{
		Assert.SkipUnless(
			Environment.GetEnvironmentVariable("OD_RUN_OPENCODE_INTEGRATION") == "1",
			"Set OD_RUN_OPENCODE_INTEGRATION=1 to run the local OpenCode CLI integration test.");

		var provider = new OpenCodeSessionProvider();
		Assert.True(await provider.IsAvailableAsync(TestContext.Current.CancellationToken));
		var current = await provider.ListSessionsAsync(new ChatSessionQuery(Environment.CurrentDirectory), TestContext.Current.CancellationToken);
		var all = await provider.ListSessionsAsync(new ChatSessionQuery(Environment.CurrentDirectory, AllProjects: true), TestContext.Current.CancellationToken);

		Assert.NotNull(current);
		Assert.NotEmpty(all);
	}

	[Fact]
	public void CodexThreadListMapsProjectAndCwd()
	{
		const string json = """
		{
		  "data": [
		    {
		      "id": "thread_1",
		      "name": "Fix the build",
		      "preview": "First line\nSecond line",
		      "cwd": "/repo",
		      "projectId": "project_1",
		      "createdAt": 1700000000,
		      "updatedAt": 1700000100
		    }
		  ]
		}
		""";
		using var document = JsonDocument.Parse(json);

		var session = Assert.Single(CodexSessionProvider.ParseThreadList(document.RootElement, "/fallback"));

		Assert.Equal("codex", session.Reference.ProviderId);
		Assert.Equal("thread_1", session.Reference.SessionId);
		Assert.Equal("/repo", session.Reference.WorkspaceDirectory);
		Assert.Equal("project_1", session.Reference.ProjectId);
		Assert.Equal("Fix the build", session.Title);
		Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000100), session.UpdatedAt);
	}

	[Fact]
	public void CodexTranscriptMapsTurnsAndCommandExecutions()
	{
		const string json = """
		{
		  "thread": {
		    "id": "thread_1",
		    "name": "Fix the build",
		    "cwd": "/repo",
		    "projectId": "project_1",
		    "createdAt": 1700000000,
		    "updatedAt": 1700000100,
		    "turns": [
		      {
		        "startedAt": 1700000000,
		        "items": [
		          { "type": "userMessage", "content": [ { "type": "text", "text": "Please fix the build." } ] },
		          { "type": "agentMessage", "text": "I will inspect it." },
		          {
		            "type": "commandExecution",
		            "id": "cmd_1",
		            "command": "dotnet build",
		            "aggregatedOutput": "Build succeeded.",
		            "status": "completed"
		          }
		        ]
		      }
		    ]
		  }
		}
		""";
		using var document = JsonDocument.Parse(json);
		var reference = new ChatSessionReference("codex", "thread_1", "/repo");

		var transcript = CodexSessionProvider.ParseTranscript(document.RootElement, reference);

		Assert.Equal("project_1", transcript.Session.Reference.ProjectId);
		Assert.Equal(3, transcript.Messages.Count);
		Assert.Equal(ChatMessageRole.User, transcript.Messages[0].Role);
		Assert.Equal("Please fix the build.", transcript.Messages[0].Text);
		Assert.Equal(ChatMessageRole.Assistant, transcript.Messages[1].Role);
		Assert.Equal("I will inspect it.", transcript.Messages[1].Text);
		Assert.Equal(ChatMessageRole.Tool, transcript.Messages[2].Role);
		var tool = Assert.Single(transcript.Messages[2].ToolCalls!);
		Assert.Equal("Command", tool.Name);
		Assert.Equal("dotnet build", tool.Input);
		Assert.Equal("Build succeeded.", tool.Output);
	}

	[Fact]
	public async Task CodexAppServerListsLocalSessionsWhenIntegrationIsEnabled()
	{
		Assert.SkipUnless(
			Environment.GetEnvironmentVariable("OD_RUN_CODEX_INTEGRATION") == "1",
			"Set OD_RUN_CODEX_INTEGRATION=1 to run the local Codex app-server integration test.");

		var provider = new CodexSessionProvider();
		Assert.True(await provider.IsAvailableAsync(TestContext.Current.CancellationToken));
		var sessions = await provider.ListSessionsAsync(
			new ChatSessionQuery(Environment.CurrentDirectory, AllProjects: true),
			TestContext.Current.CancellationToken);
		Assert.NotEmpty(sessions);
		var transcript = await provider.LoadTranscriptAsync(sessions[0].Reference, TestContext.Current.CancellationToken);
		Assert.Equal(sessions[0].Reference.SessionId, transcript.Session.Reference.SessionId);
	}

	[Fact]
	public void ClaudeSummaryReadsFirstUserCwdAndTitle()
	{
		var file = WriteClaudeSession("""
		{"type":"user","sessionId":"claude_1","cwd":"/repo","timestamp":"2026-12-03T10:00:00Z","message":{"role":"user","content":"Please fix the build."}}
		{"type":"assistant","sessionId":"claude_1","cwd":"/repo","timestamp":"2026-12-03T10:00:01Z","message":{"role":"assistant","content":[{"type":"text","text":"I will inspect it."}]}}
		""");
		try {
			var summary = ClaudeCodeSessionProvider.ParseSummary(file, "/fallback");

			Assert.NotNull(summary);
			Assert.Equal("claude-code", summary!.Reference.ProviderId);
			Assert.Equal("claude_1", summary.Reference.SessionId);
			Assert.Equal("/repo", summary.Reference.WorkspaceDirectory);
			Assert.Equal("Please fix the build.", summary.Title);
		} finally {
			file.Directory.Delete(recursive: true);
		}
	}

	[Fact]
	public void ClaudeTranscriptMapsTextToolsAndResults()
	{
		var file = WriteClaudeSession("""
		{"type":"user","sessionId":"claude_1","cwd":"/repo","timestamp":"2026-12-03T10:00:00Z","message":{"role":"user","content":"Please fix the build."}}
		{"type":"assistant","sessionId":"claude_1","cwd":"/repo","timestamp":"2026-12-03T10:00:01Z","message":{"role":"assistant","content":[{"type":"thinking","thinking":"..."},{"type":"text","text":"I will inspect it."},{"type":"tool_use","id":"toolu_1","name":"Bash","input":{"command":"dotnet build"}}]}}
		{"type":"user","sessionId":"claude_1","cwd":"/repo","timestamp":"2026-12-03T10:00:02Z","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"toolu_1","content":[{"type":"text","text":"Build succeeded."}]}]}}
		""");
		try {
			var reference = new ChatSessionReference("claude-code", "claude_1", "/repo");
			var transcript = ClaudeCodeSessionProvider.ParseTranscript(file, reference);

			Assert.Equal("Please fix the build.", transcript.Session.Title);
			Assert.Equal(3, transcript.Messages.Count);
			Assert.Equal(ChatMessageRole.User, transcript.Messages[0].Role);
			Assert.Equal(ChatMessageRole.Assistant, transcript.Messages[1].Role);
			Assert.Equal("I will inspect it.", transcript.Messages[1].Text);
			var tool = Assert.Single(transcript.Messages[1].ToolCalls!);
			Assert.Equal("Bash", tool.Name);
			Assert.Contains("dotnet build", tool.Input);
			Assert.Equal(ChatMessageRole.Tool, transcript.Messages[2].Role);
			Assert.Equal("Build succeeded.", transcript.Messages[2].Text);
		} finally {
			file.Directory.Delete(recursive: true);
		}
	}

	[Fact]
	public async Task ClaudeCodeListsLocalSessionsWhenIntegrationIsEnabled()
	{
		Assert.SkipUnless(
			Environment.GetEnvironmentVariable("OD_RUN_CLAUDE_INTEGRATION") == "1",
			"Set OD_RUN_CLAUDE_INTEGRATION=1 to run the local Claude Code integration test.");

		var provider = new ClaudeCodeSessionProvider();
		Assert.True(await provider.IsAvailableAsync(TestContext.Current.CancellationToken));
		var sessions = await provider.ListSessionsAsync(
			new ChatSessionQuery(Environment.CurrentDirectory, AllProjects: true),
			TestContext.Current.CancellationToken);
		Assert.NotEmpty(sessions);
		var transcript = await provider.LoadTranscriptAsync(sessions[0].Reference, TestContext.Current.CancellationToken);
		Assert.Equal(sessions[0].Reference.SessionId, transcript.Session.Reference.SessionId);
	}

	[Fact]
	public async Task NewProjectUsesTheSelectedFolderAndStartsANewConversation()
	{
		var registry = new ChatProviderRegistry();
		registry.Register(new StubProvider("claude-code", Array.Empty<ChatSessionSummary>()));
		var parent = Path.Combine(Path.GetTempPath(), "OpenDevelop-new-project-" + Guid.NewGuid().ToString("N"));
		var directory = Path.Combine(parent, "sample-agent-project");
		Directory.CreateDirectory(directory);
		var launched = new TaskCompletionSource<ChatSessionLaunchInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
		try {
			using var browser = new ChatSessionBrowserViewModel(
				registry,
				_ => { },
				info => { launched.TrySetResult(info); return Task.CompletedTask; });

			await browser.UseProjectFolderAsync(directory);

			Assert.Equal(directory, browser.WorkspaceDirectory);
			var launch = await launched.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
			Assert.Equal(directory, launch.WorkingDirectory);
			Assert.Equal("claude-code:new", launch.SessionKey);
		} finally {
			Directory.Delete(parent, recursive: true);
		}
	}

	[Fact]
	public void ProjectKeyUsesProjectIdAndDirectoryName()
	{
		var key = ChatProjectKey.From(new ChatSessionReference("opencode", "ses_123", "/work/repo", "project_1"));

		Assert.Equal("project_1", key.Id);
		Assert.Equal("repo", key.DisplayName);
		Assert.Equal("/work/repo", key.WorkspaceDirectory);
	}

	[Fact]
	public void ProjectKeyFallsBackToWorkspaceDirectory()
	{
		var key = ChatProjectKey.From(new ChatSessionReference("codex", "ses_123", "/work/other"));

		Assert.Equal("/work/other", key.Id);
		Assert.Equal("other", key.DisplayName);
	}

	[Fact]
	public async Task BrowserGroupsSessionsByProviderProject()
	{
		var registry = new ChatProviderRegistry();
		registry.Register(new StubProvider("opencode", new[] {
			Session("ses_1", "/work/one", "project_1"),
			Session("ses_2", "/work/one", "project_1"),
			Session("ses_3", "/work/two", "project_2"),
		}));
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);

		await browser.RefreshAsync();

		Assert.Equal(3, browser.Sessions.Count);
		Assert.Equal("project_1", browser.Sessions[0].Project.Id);
		Assert.Equal("one", browser.Sessions[0].Project.DisplayName);
		Assert.Equal("project_2", browser.Sessions[2].Project.Id);
		Assert.Same(browser.Sessions[0].Project, browser.Sessions[1].Project);
		Assert.Equal(2, browser.VisibleSessions.Select(session => session.Project).Distinct().Count());
		Assert.Equal("ses_1", browser.SelectedSession?.Reference.SessionId);
		Assert.Equal("opencode", browser.SelectedSession?.Reference.ProviderId);
	}

	[Fact]
	public async Task BrowserFiltersSessionsByTitleOrProject()
	{
		var registry = new ChatProviderRegistry();
		registry.Register(new StubProvider("opencode", new[] {
			Session("ses_1", "/work/one", "project_1", "Fix the build"),
			Session("ses_2", "/work/two", "project_2", "Write the docs"),
		}));
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		await browser.RefreshAsync();

		browser.SearchText = "docs";

		var visible = Assert.Single(browser.VisibleSessions);
		Assert.Equal("ses_2", visible.Session.Reference.SessionId);
	}

	[Fact]
	public async Task BrowserShowsLatestMessagesAndLoadsEarlierOnDemand()
	{
		var messages = Enumerable.Range(1, 205)
			.Select(index => new ChatTranscriptMessage(ChatMessageRole.User, "message " + index))
			.ToArray();
		var provider = new StubProvider("opencode", new[] { Session("ses_1", "/work/one", "project_1") }, messages);
		var registry = new ChatProviderRegistry();
		registry.Register(provider);
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);

		await browser.RefreshAsync();

		Assert.Equal(200, browser.Messages.Count);
		Assert.Equal("message 6", browser.Messages[0].Text);
		Assert.True(browser.HasEarlierMessages);

		Assert.Equal(199, browser.TranscriptScrollIndex); // the newest message

		await browser.ShowEarlierAsync();

		Assert.Equal(205, browser.Messages.Count);
		Assert.False(browser.HasEarlierMessages);
		Assert.Equal(5, browser.TranscriptScrollIndex); // "message 6", the previous first, stays in view

		browser.TranscriptSearchText = "message 20";
		Assert.Equal(0, browser.TranscriptScrollIndex); // the first match
	}

	[Fact]
	public void TranscriptFormatIncludesTextAndToolDetails()
	{
		var text = ChatSessionBrowserViewModel.FormatTranscript(new[] {
			new ChatTranscriptMessage(ChatMessageRole.User, "Please build."),
			new ChatTranscriptMessage(
				ChatMessageRole.Tool,
				string.Empty,
				ToolCalls: new[] { new ChatToolCallSummary("call", "Bash", "completed", "dotnet build", "Build succeeded.") }),
		});

		Assert.Contains("### User", text);
		Assert.Contains("Please build.", text);
		Assert.Contains("**Tool: Bash** (`completed`)", text);
		Assert.Contains("dotnet build", text);
		Assert.Contains("Build succeeded.", text);
	}

	[Fact]
	public async Task BrowserFiltersTranscriptMessages()
	{
		var messages = new[] {
			new ChatTranscriptMessage(ChatMessageRole.User, "Please inspect the parser."),
			new ChatTranscriptMessage(ChatMessageRole.Assistant, "The parser is stable."),
			new ChatTranscriptMessage(
				ChatMessageRole.Tool,
				string.Empty,
				ToolCalls: new[] { new ChatToolCallSummary("call", "Bash", "completed", "dotnet test", "passed") }),
		};
		var provider = new StubProvider("opencode", new[] { Session("ses_1", "/work/one", "project_1") }, messages);
		var registry = new ChatProviderRegistry();
		registry.Register(provider);
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		await browser.RefreshAsync();

		browser.TranscriptSearchText = "dotnet test";

		var match = Assert.Single(browser.Messages);
		Assert.Equal(nameof(ChatMessageRole.Tool), match.Role);
	}

	[Fact]
	public async Task BrowserSendsPromptAndReloadsTranscript()
	{
		var provider = new StubProvider("opencode", new[] { Session("ses_1", "/work/one", "project_1") });
		var registry = new ChatProviderRegistry();
		registry.Register(provider);
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		await browser.RefreshAsync();
		browser.PromptText = "Please continue.";

		await browser.SendPromptAsync();

		Assert.Equal("Please continue.", provider.LastPrompt);
		Assert.Equal(string.Empty, browser.PromptText);
	}

	[Fact]
	public void ClaudeStreamParsingEmitsTextToolsAndCompletion()
	{
		var state = new ClaudeCodeSessionProvider.ClaudeStreamState();

		var delta = Assert.Single(ClaudeCodeSessionProvider.ParseStreamLine(
			"""{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"hello"}}}""",
			state));
		Assert.Equal(ChatStreamEventKind.AssistantDelta, delta.Kind);
		Assert.Equal("hello", delta.Text);
		Assert.True(state.SawTextDelta);

		var reasoning = Assert.Single(ClaudeCodeSessionProvider.ParseStreamLine(
			"""{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"thinking_delta","thinking":"let me think"}}}""",
			state));
		Assert.Equal(ChatStreamEventKind.ReasoningDelta, reasoning.Kind);
		Assert.Equal("let me think", reasoning.Text);

		var assistant = ClaudeCodeSessionProvider.ParseStreamLine(
			"""{"type":"assistant","message":{"content":[{"type":"text","text":"hello"},{"type":"tool_use","id":"toolu_1","name":"Bash","input":{"command":"dotnet build"}}]}}""",
			state);
		var tool = Assert.Single(assistant);
		Assert.Equal(ChatStreamEventKind.ToolCall, tool.Kind);
		Assert.Equal("Bash", tool.ToolCall!.Name);
		Assert.Contains("dotnet build", tool.ToolCall.Input);

		var completed = Assert.Single(ClaudeCodeSessionProvider.ParseStreamLine(
			"""{"type":"result","subtype":"success"}""",
			state));
		Assert.Equal(ChatStreamEventKind.Completed, completed.Kind);
	}

	[Fact]
	public void ClaudeStreamParsingFallsBackToAssistantTextWithoutPartialMessages()
	{
		var events = ClaudeCodeSessionProvider.ParseStreamLine(
			"""{"type":"assistant","message":{"content":[{"type":"text","text":"hello"}]}}""",
			new ClaudeCodeSessionProvider.ClaudeStreamState());

		var text = Assert.Single(events);
		Assert.Equal(ChatStreamEventKind.AssistantDelta, text.Kind);
		Assert.Equal("hello", text.Text);
	}

	[Fact]
	public void OpenCodeStreamParsingEmitsTextDiffsToolsAndCompletion()
	{
		var parts = new Dictionary<string, string>();

		var first = Assert.Single(OpenCodeSessionProvider.ParseStreamLine(
			"""{"type":"text","part":{"id":"prt_1","text":"Hello"}}""",
			parts));
		Assert.Equal(ChatStreamEventKind.AssistantDelta, first.Kind);
		Assert.Equal("Hello", first.Text);

		var second = Assert.Single(OpenCodeSessionProvider.ParseStreamLine(
			"""{"type":"text","part":{"id":"prt_1","text":"Hello world"}}""",
			parts));
		Assert.Equal(" world", second.Text);

		var reasoning = Assert.Single(OpenCodeSessionProvider.ParseStreamLine(
			"""{"type":"reasoning","part":{"id":"prt_r","text":"Let me think"}}""",
			parts));
		Assert.Equal(ChatStreamEventKind.ReasoningDelta, reasoning.Kind);
		Assert.Equal("Let me think", reasoning.Text);

		var tool = Assert.Single(OpenCodeSessionProvider.ParseStreamLine(
			"""{"type":"tool","part":{"id":"call_1","name":"bash","state":{"status":"completed","input":{"command":"dotnet build"},"content":[{"type":"text","text":"Build succeeded."}]}}}""",
			parts));
		Assert.Equal(ChatStreamEventKind.ToolCall, tool.Kind);
		Assert.Equal("bash", tool.ToolCall!.Name);
		Assert.Equal("completed", tool.ToolCall.Status);
		Assert.Contains("dotnet build", tool.ToolCall.Input);
		Assert.Equal("Build succeeded.", tool.ToolCall.Output);

		var completed = Assert.Single(OpenCodeSessionProvider.ParseStreamLine(
			"""{"type":"step_finish","part":{"reason":"stop"}}""",
			parts));
		Assert.Equal(ChatStreamEventKind.Completed, completed.Kind);
	}

	[Fact]
	public void CodexStreamParsingMapsDeltasCommandsAndCompletion()
	{
		using var deltaDocument = JsonDocument.Parse(
			"""{"threadId":"thread_1","turnId":"turn_1","itemId":"item_1","delta":"hello"}""");
		var delta = CodexSessionProvider.ParseNotification("item/agentMessage/delta", deltaDocument.RootElement);
		Assert.NotNull(delta);
		Assert.Equal(ChatStreamEventKind.AssistantDelta, delta!.Kind);
		Assert.Equal("hello", delta.Text);

		using var reasoningDocument = JsonDocument.Parse(
			"""{"threadId":"thread_1","turnId":"turn_1","itemId":"item_2","delta":"considering"}""");
		var reasoning = CodexSessionProvider.ParseNotification("item/reasoning/textDelta", reasoningDocument.RootElement);
		Assert.NotNull(reasoning);
		Assert.Equal(ChatStreamEventKind.ReasoningDelta, reasoning!.Kind);
		Assert.Equal("considering", reasoning.Text);

		using var commandDocument = JsonDocument.Parse(
			"""{"item":{"id":"cmd_1","type":"commandExecution","command":"dotnet build","aggregatedOutput":"Build succeeded.","status":"completed"}}""");
		var command = CodexSessionProvider.ParseNotification("item/completed", commandDocument.RootElement);
		Assert.NotNull(command);
		Assert.Equal(ChatStreamEventKind.ToolCall, command!.Kind);
		Assert.Equal("Command", command.ToolCall!.Name);
		Assert.Equal("dotnet build", command.ToolCall.Input);
		Assert.Equal("Build succeeded.", command.ToolCall.Output);

		using var completedDocument = JsonDocument.Parse("""{"threadId":"thread_1","turn":{"id":"turn_1"}}""");
		var completed = CodexSessionProvider.ParseNotification("turn/completed", completedDocument.RootElement);
		Assert.NotNull(completed);
		Assert.Equal(ChatStreamEventKind.Completed, completed!.Kind);
	}

	[Fact]
	public void CodexPermissionRequestsMapToPadPromptsAndDecisions()
	{
		using var commandDocument = JsonDocument.Parse("""
		{"threadId":"thread_1","turnId":"turn_1","itemId":"item_1","command":"dotnet build","cwd":"/repo","reason":"inspect the build"}
		""");
		var command = CodexSessionProvider.ParsePermissionRequest(
			"item/commandExecution/requestApproval",
			commandDocument.RootElement);

		Assert.NotNull(command);
		Assert.Equal("item_1", command!.RequestId);
		Assert.Equal(ChatPermissionKind.Command, command.Kind);
		Assert.Equal("Run a command", command.Title);
		Assert.Equal("dotnet build", command.Detail);
		Assert.Equal("inspect the build", command.Reason);

		using var fileDocument = JsonDocument.Parse("""
		{"threadId":"thread_1","turnId":"turn_1","itemId":"item_2","grantRoot":"/repo","reason":"apply the patch"}
		""");
		var file = CodexSessionProvider.ParsePermissionRequest(
			"item/fileChange/requestApproval",
			fileDocument.RootElement);

		Assert.NotNull(file);
		Assert.Equal(ChatPermissionKind.FileChange, file!.Kind);
		Assert.Equal("Change files", file.Title);
		Assert.Equal("/repo", file.Detail);

		Assert.Null(CodexSessionProvider.ParsePermissionRequest(
			"item/tool/requestUserInput",
			fileDocument.RootElement));

		var allow = CodexSessionProvider.CreatePermissionResponse(ChatPermissionDecision.Allow);
		Assert.Equal("accept", allow.GetProperty("decision").GetString());
		var deny = CodexSessionProvider.CreatePermissionResponse(ChatPermissionDecision.Deny);
		Assert.Equal("decline", deny.GetProperty("decision").GetString());
	}

	[Fact]
	public async Task CodexStreamAnswersApprovalRequestsWithTheUsersDecision()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake app-server uses a POSIX shell script.");
		var directory = Path.Combine(Path.GetTempPath(), "OpenDevelop-codex-approval-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		var script = Path.Combine(directory, "fake-codex");
		await File.WriteAllTextAsync(script, """
		#!/bin/bash
		while IFS= read -r line; do
		  case "$line" in
		    *'"method":"initialize"'*)
		      printf '{"jsonrpc":"2.0","id":1,"result":{}}\n' ;;
		    *'"method":"thread/resume"'*)
		      printf '{"jsonrpc":"2.0","id":2,"result":{"thread":{"id":"thread_1"}}}\n' ;;
		    *'"method":"turn/start"'*)
		      printf '{"jsonrpc":"2.0","id":3,"result":{"turn":{"id":"turn_1"}}}\n'
		      printf '{"jsonrpc":"2.0","id":"srv_1","method":"item/commandExecution/requestApproval","params":{"threadId":"thread_1","turnId":"turn_1","itemId":"item_1","command":"echo probe","reason":"the test asked"}}\n' ;;
		    *'"id":"srv_1"'*)
		      case "$line" in
		        *'"decision":"accept"'*) reply=approved ;;
		        *) reply=denied ;;
		      esac
		      printf '{"jsonrpc":"2.0","method":"item/agentMessage/delta","params":{"threadId":"thread_1","turnId":"turn_1","delta":"%s"}}\n' "$reply"
		      printf '{"jsonrpc":"2.0","method":"turn/completed","params":{"threadId":"thread_1","turn":{"id":"turn_1"}}}\n' ;;
		  esac
		done
		""", TestContext.Current.CancellationToken);
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		try {
			var provider = new CodexSessionProvider(script, TimeSpan.FromSeconds(10));
			var session = new ChatSessionReference("codex", "thread_1", directory);
			ChatPermissionRequest? seen = null;
			var events = new List<ChatStreamEvent>();
			await foreach (var item in provider.StreamPromptAsync(
				session,
				"Run the probe.",
				(request, _) => {
					seen = request;
					return Task.FromResult(ChatPermissionDecision.Allow);
				},
				TestContext.Current.CancellationToken)) {
				events.Add(item);
			}

			Assert.NotNull(seen);
			Assert.Equal(ChatPermissionKind.Command, seen!.Kind);
			Assert.Equal("echo probe", seen.Detail);
			Assert.Equal("the test asked", seen.Reason);
			Assert.Contains(events, item => item.Kind == ChatStreamEventKind.AssistantDelta && item.Text == "approved");
			Assert.Contains(events, item => item.Kind == ChatStreamEventKind.Completed);
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}

	[Fact]
	public async Task BrowserAsksBeforeGrantingPermissionAndContinuesAfterAllow()
	{
		var session = Session("ses_1", "/work/one", "project_1", "Fix the build");
		var provider = new PermissionStubProvider(session, new[] {
			new ChatTranscriptMessage(ChatMessageRole.User, "Please run it."),
			new ChatTranscriptMessage(ChatMessageRole.Assistant, "Ran the command."),
		});
		var registry = new ChatProviderRegistry();
		registry.Register(provider);
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		await browser.RefreshAsync();

		browser.PromptText = "Run the build.";
		var sending = browser.SendPromptAsync();
		await WaitForAsync(() => browser.HasPendingPermission);

		Assert.Equal("Run a command", browser.PendingPermission!.Title);
		Assert.Equal("dotnet build", browser.PendingPermission.Detail);
		Assert.True(browser.AllowPermissionCommand.CanExecute);
		Assert.True(browser.DenyPermissionCommand.CanExecute);

		await browser.AllowPermissionAsync();
		await sending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

		Assert.Equal(ChatPermissionDecision.Allow, provider.Decision);
		Assert.False(browser.HasPendingPermission);
		Assert.False(browser.IsStreaming);
		Assert.Equal("Ran the command.", browser.Messages[^1].Text);
	}

	[Fact]
	public async Task BrowserAsksBeforeGrantingPermissionAndDeniesOnRequest()
	{
		var session = Session("ses_1", "/work/one", "project_1", "Fix the build");
		var provider = new PermissionStubProvider(session, Array.Empty<ChatTranscriptMessage>());
		var registry = new ChatProviderRegistry();
		registry.Register(provider);
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		await browser.RefreshAsync();

		browser.PromptText = "Run the build.";
		var sending = browser.SendPromptAsync();
		await WaitForAsync(() => browser.HasPendingPermission);

		await browser.DenyPermissionAsync();
		await sending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

		Assert.Equal(ChatPermissionDecision.Deny, provider.Decision);
		Assert.False(browser.HasPendingPermission);
	}

	[Fact]
	public async Task BrowserStreamsReplyIntoLivePanelAndReloadsTranscript()
	{
		var session = Session("ses_1", "/work/one", "project_1", "Fix the build");
		var provider = new StreamingStubProvider(session, new[] {
			new ChatTranscriptMessage(ChatMessageRole.User, "Please continue."),
			new ChatTranscriptMessage(ChatMessageRole.Assistant, "Hello from the provider."),
		});
		var registry = new ChatProviderRegistry();
		registry.Register(provider);
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		await browser.RefreshAsync();
		var streamed = new List<string>();
		var reasoning = new List<string>();
		var activity = new List<string>();
		browser.PropertyChanged += (_, e) => {
			if (e.PropertyName == nameof(ChatSessionBrowserViewModel.StreamingText))
				streamed.Add(browser.StreamingText);
			else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.StreamingReasoning))
				reasoning.Add(browser.StreamingReasoning);
			else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.StreamingActivity))
				activity.Add(browser.StreamingActivity);
		};

		browser.PromptText = "Please continue.";
		await browser.SendPromptAsync();

		Assert.Contains("Hello", streamed);
		Assert.Contains("Hello from the provider.", streamed);
		Assert.Contains("Thinking it over.", reasoning);
		Assert.Contains(activity, value => value.Contains("Command — inProgress", StringComparison.Ordinal));
		Assert.Equal("Please continue.", provider.LastPrompt);
		Assert.Equal(string.Empty, browser.PromptText);
		Assert.False(browser.IsStreaming);
		Assert.False(browser.HasLiveResponse);
		Assert.False(browser.HasStreamingReasoning);
		Assert.False(browser.HasStreamingActivity);
		Assert.True(provider.LoadCount > 1);
		Assert.Equal("Hello from the provider.", browser.Messages[^1].Text);
	}

	[Fact]
	public async Task BrowserCopiesASingleMessage()
	{
		var messages = new[] {
			new ChatTranscriptMessage(ChatMessageRole.User, "Please inspect the parser."),
			new ChatTranscriptMessage(ChatMessageRole.Assistant, "The parser is stable."),
		};
		var provider = new StubProvider("opencode", new[] { Session("ses_1", "/work/one", "project_1") }, messages);
		var registry = new ChatProviderRegistry();
		registry.Register(provider);
		string? copied = null;
		using var browser = new ChatSessionBrowserViewModel(registry, text => copied = text, _ => Task.CompletedTask);
		await browser.RefreshAsync();

		await browser.CopyMessageAsync(browser.Messages[1]);

		Assert.NotNull(copied);
		Assert.Contains("### Assistant", copied, StringComparison.Ordinal);
		Assert.Contains("The parser is stable.", copied, StringComparison.Ordinal);
		Assert.DoesNotContain("Please inspect the parser.", copied, StringComparison.Ordinal);
	}

	[Fact]
	public void ProviderRegistryRejectsDuplicateIds()
	{
		var registry = new ChatProviderRegistry();
		registry.Register(new StubProvider("opencode"));

		var exception = Assert.Throws<InvalidOperationException>(() => registry.Register(new StubProvider("opencode")));

		Assert.Contains("already registered", exception.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void ProviderRegistryRaisesChangedWhenAProviderIsAdded()
	{
		var registry = new ChatProviderRegistry();
		var changed = 0;
		registry.ProvidersChanged += (_, _) => changed++;

		registry.Register(new StubProvider("codex"));

		Assert.Equal(1, changed);
		Assert.Equal("codex", Assert.Single(registry.Providers).Id);
	}

	[Fact]
	public void OpenCodeLaunchInfoUsesTheSessionAndResumeCommand()
	{
		var provider = new OpenCodeSessionProvider("/usr/local/bin/opencode");
		var reference = new ChatSessionReference("opencode", "ses_123", "/repo with space");

		var launch = provider.CreateLaunchInfo(reference);

		Assert.Equal("/usr/local/bin/opencode", launch.Executable);
		Assert.Equal(new[] { "--session", "ses_123", "/repo with space" }, launch.Arguments);
		Assert.Equal("/repo with space", launch.WorkingDirectory);
		Assert.Equal("opencode:ses_123", launch.SessionKey);
		Assert.Equal("/usr/local/bin/opencode --session ses_123 \"/repo with space\"", ChatCommandLine.Format(launch));
	}

	[Fact]
	public void OpenCodeNewSessionUsesTheClientSessionIdPrefix()
	{
		var provider = new OpenCodeSessionProvider("/usr/local/bin/opencode");

		var launch = provider.CreateNewSessionLaunchInfo("/repo");

		Assert.StartsWith("ses_", launch.Arguments[1], StringComparison.Ordinal);
		Assert.Equal("opencode:" + launch.Arguments[1], launch.SessionKey);
	}

	static FileInfo WriteClaudeSession(string content)
	{
		var directory = Path.Combine(Path.GetTempPath(), "OpenDevelop-claude-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		var file = Path.Combine(directory, "session.jsonl");
		File.WriteAllText(file, content);
		return new FileInfo(file);
	}

	static ChatSessionSummary Session(string id, string directory, string projectId, string? title = null)
		=> new(new ChatSessionReference("opencode", id, directory, projectId), title ?? id);

	static async Task WaitForAsync(Func<bool> condition)
	{
		for (var attempt = 0; attempt < 200 && !condition(); attempt++)
			await Task.Delay(10, TestContext.Current.CancellationToken);
		Assert.True(condition(), "The expected state was not reached in time.");
	}

	[Fact]
	public void Chat_model_is_kept_per_agent_and_reaches_the_agent()
	{
		var registry = new ChatProviderRegistry();
		var codex = new CodexSessionProvider("codex");
		registry.Register(new StubProvider("opencode", Array.Empty<ChatSessionSummary>()));
		registry.Register(codex);
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		browser.InitializeChatModels(new Dictionary<string, string> { ["codex"] = "gpt-6-luna" });
		Assert.Equal("gpt-6-luna", codex.Model);

		Assert.Equal("opencode", browser.SelectedProvider!.Id);
		Assert.Equal(ChatSessionBrowserViewModel.DefaultModelLabel, browser.ChatModel);
		browser.ChatModel = ("  opencode/deepseek-v4.1-flash-free ");
		Assert.Equal("opencode/deepseek-v4.1-flash-free", browser.ChatModel);

		browser.SelectedProvider = browser.Providers[1];
		Assert.Equal("gpt-6-luna", browser.ChatModel);
		browser.ChatModel = ChatSessionBrowserViewModel.DefaultModelLabel;
		Assert.Null(codex.Model);
		browser.SelectedProvider = browser.Providers[0];
		Assert.Equal("opencode/deepseek-v4.1-flash-free", browser.ChatModel);
	}

	[Fact]
	public void Model_list_starts_with_the_default_and_keeps_a_typed_model()
	{
		var list = new[] { new ChatModelChoice("a"), new ChatModelChoice("b"), new ChatModelChoice("a") };
		Assert.Equal(new[] { ChatSessionBrowserViewModel.DefaultModelLabel, "a", "b" }, ChatSessionBrowserViewModel.ModelItems(list, "b"));
		Assert.Equal(new[] { ChatSessionBrowserViewModel.DefaultModelLabel, "a", "b", "typed" }, ChatSessionBrowserViewModel.ModelItems(list, "typed"));
		Assert.Equal(new[] { ChatSessionBrowserViewModel.DefaultModelLabel, "a", "b" }, ChatSessionBrowserViewModel.ModelItems(list, ChatSessionBrowserViewModel.DefaultModelLabel));
	}

	[Fact]
	public void Codex_chat_model_is_passed_to_every_launch()
	{
		var codex = new CodexSessionProvider("codex") { Model = "gpt-6-luna" };
		var launch = codex.CreateNewSessionLaunchInfo("/work");
		Assert.Equal(new[] { "-m", "gpt-6-luna", "-C", "/work" }, launch.Arguments);
		var resume = codex.CreateLaunchInfo(new ChatSessionReference("codex", "s1", "/work"));
		Assert.Equal(new[] { "resume", "-m", "gpt-6-luna", "-C", "/work", "s1" }, resume.Arguments);
		codex.Model = " ";
		Assert.Equal(new[] { "-C", "/work" }, codex.CreateNewSessionLaunchInfo("/work").Arguments);
	}

	[Fact]
	public void Claude_chat_model_is_passed_to_terminal_launches()
	{
		var claude = new ClaudeCodeSessionProvider("claude", "/tmp/none") { Model = "haiku" };
		Assert.Equal(new[] { "--model", "haiku", "--resume", "s1" }, claude.CreateLaunchInfo(new ChatSessionReference("claude-code", "s1", "/work")).Arguments);
	}

	[Fact]
	public void Codex_models_come_from_its_cache_listed_entries_in_priority_order()
	{
		using var document = System.Text.Json.JsonDocument.Parse("""
			{ "models": [
				{ "slug": "b", "priority": 2, "visibility": "list", "description": "Second" },
				{ "slug": "hidden", "priority": 0, "visibility": "hide" },
				{ "slug": "a", "priority": 1, "visibility": "list", "description": "First" }
			] }
			""");
		var models = CodexSessionProvider.ParseModelCache(document.RootElement);
		Assert.Equal(new[] { "a", "b" }, models.Select(m => m.Id));
		Assert.Equal("First", models[0].Description);
	}

	[Fact]
	public void Codex_models_have_names_efforts_and_a_fast_mode_and_the_newest_of_each_family_is_common()
	{
		using var document = System.Text.Json.JsonDocument.Parse("""
			{ "models": [
				{ "slug": "gpt-6.2-sol", "display_name": "GPT-6.2-Sol", "default_reasoning_level": "medium",
				  "supported_reasoning_levels": [ { "effort": "low" }, { "effort": "xhigh" } ],
				  "service_tiers": [ { "id": "priority", "name": "Fast", "description": "2x speed" } ] },
				{ "slug": "gpt-6.1-sol", "display_name": "GPT-6.1-Sol" },
				{ "slug": "gpt-6.1-terra", "display_name": "GPT-6.1 Terra" } ] }
			""");
		var models = CodexSessionProvider.ParseModelCache(document.RootElement);
		Assert.Equal(new[] { "GPT-6.2 Sol", "GPT-6.1 Sol", "GPT-6.1 Terra" }, models.Select(m => m.Name));
		Assert.Equal(new[] { true, false, true }, models.Select(m => m.IsCommon));
		Assert.Equal(new[] { "low", "xhigh" }, models[0].Efforts);
		Assert.Equal(("medium", "2x speed"), (models[0].DefaultEffort, models[0].FastDescription));
		Assert.Null(models[2].FastDescription);
	}

	[Fact]
	public void Claude_models_come_from_its_initialize_answer()
	{
		var models = ClaudeCodeSessionProvider.ParseModels("""
			{"type":"other"}
			{"type":"control_response","response":{"subtype":"success","response":{"models":[{"value":"default","resolvedModel":"claude-sonnet-5-5","displayName":"Default (recommended)"},{"value":"opus","resolvedModel":"claude-opus-5-5","displayName":"Opus 5.5","description":"Best","supportedEffortLevels":["low","max"],"supportsFastMode":true},{"value":"sonnet","resolvedModel":"claude-sonnet-5-5","displayName":"Sonnet 5.5"},{"value":"claude-opus-5","displayName":"Opus 5"}]}}}
			""");
		Assert.Equal(new[] { "Opus 5.5", "Sonnet 5.5", "Opus 5" }, models.Select(m => m.Name));
		Assert.Equal(new[] { true, true, false }, models.Select(m => m.IsCommon));
		Assert.Equal(new[] { false, true, false }, models.Select(m => m.IsDefault));
		Assert.Equal(new[] { "low", "max" }, models[0].Efforts);
		Assert.NotNull(models[0].FastDescription);
		Assert.Null(models[1].FastDescription);
	}

	[Fact]
	public async Task Output_that_a_program_does_not_wait_for_is_read_whole()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The program is a POSIX shell script.");
		string text = await ChatProcessRunner.RunToFileAsync("/bin/sh", new[] { "-c", "head -c 300000 /dev/zero | tr '\\0' 'x'; echo \"$1\"", "sh", "a b" }, Path.GetTempPath(), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
		Assert.Equal(300_004, text.Length);
		Assert.EndsWith("a b\n", text);
	}

	/// <summary>Asks the installed CLIs for their models, which costs nothing. OD_CHAT_LIVE_MODELS=1.</summary>
	[Fact]
	public async Task Installed_agents_list_their_models()
	{
		Assert.SkipWhen(Environment.GetEnvironmentVariable("OD_CHAT_LIVE_MODELS") != "1", "Set OD_CHAT_LIVE_MODELS=1 to ask the installed CLIs.");
		foreach (IChatModelProvider agent in new IChatModelProvider[] { new OpenCodeSessionProvider(), new CodexSessionProvider(), new ClaudeCodeSessionProvider() }) {
			var models = await agent.ListModelsAsync(TestContext.Current.CancellationToken);
			TestContext.Current.TestOutputHelper?.WriteLine(agent.GetType().Name + " " + models.Count);
			foreach (var model in models.Where(model => model.IsCommon))
				TestContext.Current.TestOutputHelper?.WriteLine($"  {model.Name} | {model.Description} | {string.Join(",", model.Efforts)} | {model.FastDescription}");
			Assert.Contains(models, model => model.Efforts.Count > 0);
		}
	}

	[Theory]
	[InlineData("GPT-6.2-Sol", "gpt-6.2-sol", "GPT-6.2 Sol")]
	[InlineData("MiMo-V2.6-Flash", "mimo-v2.6-flash", "MiMo V2.6 Flash")]
	[InlineData("kimi-k2.7-code", "kimi-k2.7-code", "Kimi K2.7 Code")]
	[InlineData("DeepSeek V4.1 Flash 1214", "deepseek-v4.1-flash", "DeepSeek V4.1 Flash")]
	[InlineData("DeepSeek V4.1 Flash 1017", "deepseek-v4.1-flash:1017", "DeepSeek V4.1 Flash 1017")]
	[InlineData(null, "gpt-oss:20b", "Gpt Oss 20b")]
	public void Model_names_have_one_form(string? name, string id, string expected)
		=> Assert.Equal(expected, ChatModelNames.Format(name, id));

	[Fact]
	public void Model_list_is_short_expands_and_filters()
	{
		var list = new[] { new ChatModelChoice("a", "First"), new ChatModelChoice("b") { IsCommon = false }, new ChatModelChoice("c") { IsCommon = false } };
		string[] Ids(string selected, bool all = false, string filter = "") => ChatSessionBrowserViewModel.ModelRows(list, selected, all, filter).Select(row => row.Id).ToArray();
		Assert.Equal(new[] { "", "a" }, Ids(""));
		Assert.Equal(new[] { "", "a", "b" }, Ids("b"));
		Assert.Equal(new[] { "", "a", "b", "c" }, Ids("", all: true));
		Assert.Equal(new[] { "", "a", "c" }, Ids("c", all: true, filter: "first"));
		Assert.Equal(new[] { "", "a", "gone" }, Ids("gone"));
	}

	[Fact]
	public async Task Effort_and_fast_mode_reach_the_agent_only_when_the_model_takes_them()
	{
		var agent = new ModelStub(
			new ChatModelChoice("big") { Efforts = new[] { "low", "high" }, DefaultEffort = "low", FastDescription = "2x" },
			new ChatModelChoice("small"));
		var registry = new ChatProviderRegistry();
		registry.Register(agent);
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		await browser.LoadChatModelsAsync();
		Assert.False(browser.HasEfforts);

		browser.SelectedModel = browser.ChatModels.Single(row => row.Id == "big");
		Assert.Equal(new[] { "Default (Low)", "Low", "High" }, browser.ChatEfforts.Select(row => row.Name));
		Assert.Equal("low", agent.Effort);
		browser.SelectedEffort = browser.ChatEfforts[2];
		browser.ChatFast = true;
		Assert.Equal(("big", "high", true, "High"), (agent.Model, agent.Effort, agent.Fast, browser.ChatEffortName));

		browser.SelectedModel = null; // the list while its items are replaced
		browser.SelectedModel = browser.ChatModels.Single(row => row.Id == "small");
		Assert.Equal(("small", null, false, ""), (agent.Model, agent.Effort, agent.Fast, browser.ChatEffortName));
		Assert.False(browser.HasFastMode || browser.HasEfforts);
		browser.SelectedModel = browser.ChatModels[0]; // the agent's default, which its list does not name
		Assert.Equal((null, null, false, ""), (agent.Model, agent.Effort, agent.Fast, browser.ChatEffortName));

		// The choice comes back with the model.
		browser.SelectedModel = browser.ChatModels.Single(row => row.Id == "big");
		Assert.Equal(("high", true), (agent.Effort, agent.Fast));
	}

	[Fact]
	public void Effort_and_fast_mode_are_passed_on_the_command_line()
	{
		var claude = new ClaudeCodeSessionProvider("claude", "/tmp/none") { Model = "opus", Effort = "high", Fast = true };
		Assert.Equal(new[] { "--model", "opus", "--effort", "high", "--settings", """{"fastMode":true}""", "--resume", "s1" }, claude.CreateLaunchInfo(new ChatSessionReference("claude-code", "s1", "/work")).Arguments);
		var codex = new CodexSessionProvider("codex") { Model = "gpt-6.2-sol", Effort = "xhigh", Fast = true };
		Assert.Equal(new[] { "-m", "gpt-6.2-sol", "-c", "model_reasoning_effort=xhigh", "-c", "service_tier=fast", "-C", "/work" }, codex.CreateNewSessionLaunchInfo("/work").Arguments);
	}

	[Fact]
	public async Task The_note_about_a_missing_agent_is_written_again_in_another_language()
	{
		var agent = new ModelStub { Available = false, InstallHint = "Install it." };
		var registry = new ChatProviderRegistry();
		registry.Register(agent);
		using var browser = new ChatSessionBrowserViewModel(registry, _ => { }, _ => Task.CompletedTask);
		await browser.RefreshAsync();
		Assert.Equal("Install it.", browser.StatusText);
		Assert.False(browser.IsBusy);

		agent.InstallHint = "Installieren Sie es.";
		browser.Relocalize();
		Assert.Equal("Installieren Sie es.", browser.StatusText);
	}

	sealed class ModelStub(params ChatModelChoice[] models) : IChatSessionProvider, IChatModelProvider
	{
		public string Id => "stub";
		public string DisplayName => "Stub";
		public string InstallHint { get; set; } = "";
		public bool Available { get; init; } = true;
		public ChatProviderCapabilities Capabilities => ChatProviderCapabilities.ListSessions;
		public string? Model { get; set; }
		public string? Effort { get; set; }
		public bool Fast { get; set; }
		public Task<IReadOnlyList<ChatModelChoice>> ListModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ChatModelChoice>>(models);
		public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(Available);		public Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(ChatSessionQuery query, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ChatSessionSummary>>(Array.Empty<ChatSessionSummary>());
		public Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public Task SendPromptAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default) => throw new NotSupportedException();
		public ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference session) => throw new NotSupportedException();
		public ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory) => throw new NotSupportedException();
	}

	[Fact]
	public void OpenCode_models_come_from_its_server()
	{
		var models = OpenCodeSessionProvider.ParseModels("""
			{ "data": [
				{ "id": "x/y:free", "providerID": "openrouter", "name": "Y (free)", "limit": { "context": 1048576 } },
				{ "id": "claude-opus-5-5", "providerID": "anthropic", "name": "Claude Opus 5.5", "variants": [ { "id": "low" }, { "id": "max" } ] },
				{ "id": "claude-opus-5-5-fast", "providerID": "anthropic", "name": "Claude Opus 5.5 Fast" },
				{ "id": "lyria", "providerID": "openrouter", "name": "Lyria", "capabilities": { "tools": false } },
				{ "id": "deepseek-v4.1-flash-free", "providerID": "opencode", "name": "DeepSeek V4.1 Flash 1214 Free", "limit": { "context": 200000 } } ] }
			""");
		Assert.Equal(new[] { "opencode/deepseek-v4.1-flash-free", "anthropic/claude-opus-5-5", "openrouter/x/y:free" }, models.Select(m => m.Id));
		Assert.Equal(new[] { "DeepSeek V4.1 Flash", "Claude Opus 5.5", "Y" }, models.Select(m => m.Name));
		Assert.Equal(new[] { "Free · 200K context", "Anthropic", "Openrouter · Free · 1M context" }, models.Select(m => m.Description));
		Assert.Equal(new[] { true, false, false }, models.Select(m => m.IsCommon));
		Assert.Equal(new[] { "low", "max" }, models[1].Efforts);
		Assert.NotNull(models[1].FastDescription);
	}


	[Theory]
	[InlineData(true, "codex", "gpt-6-luna", "claude-code", "haiku", "codex", "gpt-6-luna")]
	[InlineData(true, "codex", "", "claude-code", "haiku", "codex", null)]
	[InlineData(false, "codex", "gpt-6-luna", "claude-code", "haiku", "claude-code", "haiku")]
	[InlineData(false, "codex", "gpt-6-luna", "claude-code", " ", "claude-code", null)]
	[InlineData(false, "codex", "gpt-6-luna", "", "haiku", "codex", "gpt-6-luna")]
	public void Completion_follows_the_chat_unless_turned_off(bool useChat, string chatId, string chatModel, string completionId, string completionModel, string expectedId, string? expectedModel)
	{
		var (id, model) = ChatCompletionRouting.Resolve(useChat, chatId, chatModel, completionId, completionModel);
		Assert.Equal(expectedId, id);
		Assert.Equal(expectedModel, model);
	}

	sealed class StubProvider(
		string id,
		IReadOnlyList<ChatSessionSummary>? sessions = null,
		IReadOnlyList<ChatTranscriptMessage>? transcriptMessages = null) : IChatSessionProvider
	{
		public string Id { get; } = id;
		public string DisplayName => id;
		public string InstallHint => id + " is not installed.";
		public string? LastPrompt { get; private set; }
		public ChatProviderCapabilities Capabilities => sessions == null
			? ChatProviderCapabilities.NewSession
			: ChatProviderCapabilities.ListSessions | ChatProviderCapabilities.LoadTranscript | ChatProviderCapabilities.NewSession | ChatProviderCapabilities.AllProjects | ChatProviderCapabilities.SendPrompt;
		public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
		public Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(ChatSessionQuery query, CancellationToken cancellationToken = default)
			=> Task.FromResult(sessions ?? (IReadOnlyList<ChatSessionSummary>)Array.Empty<ChatSessionSummary>());
		public Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference session, CancellationToken cancellationToken = default)
			=> Task.FromResult(new ChatTranscript(
				sessions!.First(item => item.Reference.SessionId == session.SessionId),
				transcriptMessages ?? Array.Empty<ChatTranscriptMessage>()));
		public Task SendPromptAsync(ChatSessionReference session, string prompt, CancellationToken cancellationToken = default)
		{
			LastPrompt = prompt;
			return Task.CompletedTask;
		}
		public ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference session)
			=> new(id, new[] { "--resume", session.SessionId }, session.WorkspaceDirectory, id, id + ":" + session.SessionId);
		public ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory)
			=> new(id, Array.Empty<string>(), workspaceDirectory, id, id + ":new");
	}

	sealed class StreamingStubProvider(
		ChatSessionSummary session,
		IReadOnlyList<ChatTranscriptMessage> messages) : IChatSessionProvider, IChatStreamingSessionProvider
	{
		public string Id => session.Reference.ProviderId;
		public string DisplayName => Id;
		public string InstallHint => Id + " is not installed.";
		public string? LastPrompt { get; private set; }
		public int LoadCount { get; private set; }
		public ChatProviderCapabilities Capabilities =>
			ChatProviderCapabilities.ListSessions |
			ChatProviderCapabilities.LoadTranscript |
			ChatProviderCapabilities.NewSession |
			ChatProviderCapabilities.SendPrompt |
			ChatProviderCapabilities.StreamUpdates;
		public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
		public Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(ChatSessionQuery query, CancellationToken cancellationToken = default)
			=> Task.FromResult<IReadOnlyList<ChatSessionSummary>>(new[] { session });
		public Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference reference, CancellationToken cancellationToken = default)
		{
			LoadCount++;
			return Task.FromResult(new ChatTranscript(session, messages));
		}
		public Task SendPromptAsync(ChatSessionReference reference, string prompt, CancellationToken cancellationToken = default)
		{
			LastPrompt = prompt;
			return Task.CompletedTask;
		}
		public async IAsyncEnumerable<ChatStreamEvent> StreamPromptAsync(
			ChatSessionReference reference,
			string prompt,
			Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler = null,
			[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
		{
			LastPrompt = prompt;
			await Task.CompletedTask;
			yield return new ChatStreamEvent(ChatStreamEventKind.ReasoningDelta, "Thinking it over.");
			yield return new ChatStreamEvent(
				ChatStreamEventKind.ToolCall,
				ToolCall: new ChatToolCallSummary("call_1", "Command", "inProgress", "dotnet build"));
			yield return new ChatStreamEvent(ChatStreamEventKind.AssistantDelta, "Hello");
			yield return new ChatStreamEvent(ChatStreamEventKind.AssistantDelta, " from the provider.");
			yield return new ChatStreamEvent(ChatStreamEventKind.Completed);
		}
		public ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference reference)
			=> new(Id, new[] { "--resume", reference.SessionId }, reference.WorkspaceDirectory, Id, Id + ":" + reference.SessionId);
		public ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory)
			=> new(Id, Array.Empty<string>(), workspaceDirectory, Id, Id + ":new");
	}

	sealed class PermissionStubProvider(
		ChatSessionSummary session,
		IReadOnlyList<ChatTranscriptMessage> messages) : IChatSessionProvider, IChatStreamingSessionProvider
	{
		public string Id => session.Reference.ProviderId;
		public string DisplayName => Id;
		public string InstallHint => Id + " is not installed.";
		public ChatPermissionDecision? Decision { get; private set; }
		public ChatProviderCapabilities Capabilities =>
			ChatProviderCapabilities.ListSessions |
			ChatProviderCapabilities.LoadTranscript |
			ChatProviderCapabilities.NewSession |
			ChatProviderCapabilities.SendPrompt |
			ChatProviderCapabilities.StreamUpdates;
		public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
		public Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(ChatSessionQuery query, CancellationToken cancellationToken = default)
			=> Task.FromResult<IReadOnlyList<ChatSessionSummary>>(new[] { session });
		public Task<ChatTranscript> LoadTranscriptAsync(ChatSessionReference reference, CancellationToken cancellationToken = default)
			=> Task.FromResult(new ChatTranscript(session, messages));
		public Task SendPromptAsync(ChatSessionReference reference, string prompt, CancellationToken cancellationToken = default)
			=> Task.CompletedTask;
		public async IAsyncEnumerable<ChatStreamEvent> StreamPromptAsync(
			ChatSessionReference reference,
			string prompt,
			Func<ChatPermissionRequest, CancellationToken, Task<ChatPermissionDecision>>? permissionHandler = null,
			[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
		{
			await Task.CompletedTask;
			if (permissionHandler != null) {
				var request = new ChatPermissionRequest(
					"item_1",
					ChatPermissionKind.Command,
					"Run a command",
					"dotnet build",
					"inspect the build");
				Decision = await permissionHandler(request, cancellationToken);
			}
			var answer = Decision == ChatPermissionDecision.Deny
				? "The command was not run."
				: "Ran the command.";
			yield return new ChatStreamEvent(ChatStreamEventKind.AssistantDelta, answer);
			yield return new ChatStreamEvent(ChatStreamEventKind.Completed);
		}
		public ChatSessionLaunchInfo CreateLaunchInfo(ChatSessionReference reference)
			=> new(Id, new[] { "--resume", reference.SessionId }, reference.WorkspaceDirectory, Id, Id + ":" + reference.SessionId);
		public ChatSessionLaunchInfo CreateNewSessionLaunchInfo(string workspaceDirectory)
			=> new(Id, Array.Empty<string>(), workspaceDirectory, Id, Id + ":new");
	}
}
