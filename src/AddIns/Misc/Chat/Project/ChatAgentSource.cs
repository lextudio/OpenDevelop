using System.Text.RegularExpressions;

namespace OpenDevelop.Chat;

/// <summary>
/// A coding agent that another extension adds to the Chat window: a command line that speaks the Agent Client Protocol
/// (https://agentclientprotocol.com) over stdin and stdout, version 1.
/// </summary>
/// <param name="Id">A unique and stable id, such as <c>copilot</c>: lower-case letters, digits, '-' and '.'. Settings are kept under it.</param>
/// <param name="Name">The name users see.</param>
/// <param name="Command">The executable: an absolute path, or a name that is looked up on PATH and in the usual install folders.</param>
/// <param name="Arguments">The arguments that start it as an ACP server.</param>
public sealed record ChatAgentDescription(string Id, string Name, string Command, IReadOnlyList<string> Arguments)
{
	/// <summary>An environment variable whose value, when set, takes the place of <see cref="Command"/>.</summary>
	public string? CommandVariable { get; init; }

	/// <summary>What to tell a user who does not have it, such as the command that installs it.</summary>
	public string? InstallHint { get; init; }

	/// <summary>Up to three letters for the agent's badge; null for the first two of its name.</summary>
	public string? Badge { get; init; }

	/// <summary>The arguments that start a new conversation in a terminal; null when it has no terminal UI.</summary>
	public IReadOnlyList<string>? NewTerminalArguments { get; init; }

	/// <summary>The arguments that go on with a session in a terminal, <c>{sessionId}</c> standing for its id; null when it cannot.</summary>
	public IReadOnlyList<string>? ResumeTerminalArguments { get; init; }
}

/// <summary>
/// The service <c>OpenDevelop.Chat.Agents</c> that other extensions offer to the Chat add-in: the agents to add to its
/// window. Every extension may offer one. They have a copy of the interface and its record.
/// </summary>
public interface IChatAgentSource
{
	Task<IReadOnlyList<ChatAgentDescription>> GetAgentsAsync(CancellationToken cancellationToken);
}

static partial class ChatAgentDescriptions
{
	internal const string ServiceName = "OpenDevelop.Chat.Agents";
	internal static readonly Version ServiceVersion = new(1, 0);

	[GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,63}$")]
	private static partial Regex ValidId();

	/// <summary>Adds the usable ones of <paramref name="added"/> to <paramref name="agents"/>; an id that is taken stays with its first owner.</summary>
	internal static void Merge(IList<ChatAgentDescription> agents, IEnumerable<string> builtIn, IEnumerable<ChatAgentDescription?>? added, Action<string> report)
	{
		foreach (var agent in added ?? Array.Empty<ChatAgentDescription>()) {
			if (agent?.Id == null || !ValidId().IsMatch(agent.Id))
				report($"The agent id '{agent?.Id}' is not valid: lower-case letters, digits, '-' and '.'.");
			else if (string.IsNullOrWhiteSpace(agent.Name) || string.IsNullOrWhiteSpace(agent.Command) || agent.Arguments == null)
				report($"The agent '{agent.Id}' needs a name, a command and its arguments.");
			else if (builtIn.Contains(agent.Id) || agents.Any(other => other.Id == agent.Id))
				report($"There is an agent '{agent.Id}' already.");
			else
				agents.Add(agent);
		}
	}
}
