using OpenDevelop.Chat.Providers;
using Xunit;

namespace OpenDevelop.Chat.Tests;

public sealed class ChatExecutableLocatorTests : IDisposable
{
	readonly string root = Path.Combine(Path.GetTempPath(), "od-chat-locator-" + Guid.NewGuid().ToString("N"));
	// A command no machine has, so neither PATH nor the usual bin folders can answer for it.
	readonly string command = "od-missing-agent-" + Guid.NewGuid().ToString("N");

	public ChatExecutableLocatorTests() => Directory.CreateDirectory(root);

	public void Dispose() => Directory.Delete(root, recursive: true);

	string Executable(params string[] parts)
	{
		var path = Path.Combine(new[] { root }.Concat(parts).ToArray());
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, "#!/bin/sh\n");
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		return path;
	}

	[Fact]
	public void Desktop_app_copy_is_used_when_no_CLI_is_installed()
	{
		var desktop = Executable("Agent.app", "Contents", "Resources", "agent-cli");
		var found = ChatExecutableLocator.Resolve("OD_TEST_UNSET_" + command, command, new[] { Path.Combine(root, "missing") }, new[] { desktop });
		Assert.Equal(desktop, found);
	}

	[Fact]
	public void Installed_CLI_wins_over_the_desktop_app_copy()
	{
		var installed = Executable("bin", "agent");
		var desktop = Executable("Agent.app", "agent");
		Assert.Equal(installed, ChatExecutableLocator.Resolve("OD_TEST_UNSET_" + command, command, new[] { installed }, new[] { desktop }));
	}

	[Fact]
	public void Bare_command_is_returned_when_nothing_is_found()
		=> Assert.Equal(command, ChatExecutableLocator.Resolve("OD_TEST_UNSET_" + command, command, Array.Empty<string>(), new[] { Path.Combine(root, "missing") }));

	[Fact]
	public void File_without_execute_permission_is_skipped()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no execute bit.");
		var plain = Path.Combine(root, "plain");
		File.WriteAllText(plain, "not a program");
		File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		Assert.Equal(command, ChatExecutableLocator.Resolve("OD_TEST_UNSET_" + command, command, Array.Empty<string>(), new[] { plain }));
	}

	[Fact]
	public void Versioned_copies_are_listed_newest_version_first()
	{
		var older = Executable("versions", "2.1.9", "build-a", "claude");
		var newer = Executable("versions", "2.1.10", "build-b", "claude");
		Directory.CreateDirectory(Path.Combine(root, "versions", "not-a-version"));
		var listed = ChatExecutableLocator.Versioned(Path.Combine(root, "versions"), version => ChatExecutableLocator.Subdirectories(version)
			.Select(build => Path.Combine(build, "claude"))).ToArray();
		Assert.Equal(new[] { newer, older }, listed);
	}
}
