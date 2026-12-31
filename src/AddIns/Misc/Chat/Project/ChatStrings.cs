using System.Globalization;
using System.Text.Json;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.Chat;

/// <summary>
/// The texts Chat's view model writes (status lines, hints, model and effort names), in the IDE's language. They are
/// <c>OpenDevelop.Chat.*</c> keys of <c>.vsextension/string-resources.json</c>, the file the IDE also reads for the
/// manifest's <c>%Key%</c> names and the views' <c>{core:Localize}</c>; its translations sit in culture folders beside it.
/// The add-in host does not know the IDE's language, so <see cref="LoadAsync"/> asks the IDE once for every key; until
/// then (and in tests) the English texts embedded in the assembly answer.
/// </summary>
static class ChatStrings
{
	const string Prefix = "OpenDevelop.Chat.";
	const char Separator = '\u001F';

	static readonly IReadOnlyDictionary<string, string> english = LoadEnglish();
	static IReadOnlyDictionary<string, string>? localized;
	static int followsLanguage;

	/// <summary>The text of <c>OpenDevelop.Chat.<paramref name="name"/></c>.</summary>
	public static string Text(string name)
	{
		string key = Prefix + name;
		if (localized != null && localized.TryGetValue(key, out string? text))
			return text;
		return english.TryGetValue(key, out string? neutral) ? neutral : key;
	}

	/// <summary><see cref="Text"/> with its <c>{0}</c> placeholders filled.</summary>
	public static string Format(string name, params object?[] args) => string.Format(CultureInfo.CurrentCulture, Text(name), args);

	/// <summary>That <paramref name="executable"/> could not be started, and what to do: <paramref name="hint"/>, or to install it.</summary>
	public static string CannotStart(string executable, string? hint = null)
		=> Format("Error.CannotStart", executable) + " " + (string.IsNullOrWhiteSpace(hint) ? Text("Error.InstallOnPath") : hint);

	/// <summary>
	/// Reads every text in the IDE's language, in one call, once; with <paramref name="reload"/> again (after the user
	/// switched the language). A failed call keeps what was there; a text the IDE does not have is English.
	/// </summary>
	public static async Task LoadAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken, bool reload = false)
	{
		// The options pages show these texts too, also when the Chat window, which follows the language itself, was never open.
		if (Interlocked.Exchange(ref followsLanguage, 1) == 0) {
			try {
				await extensibility.Shell().SubscribeUILanguageChangedAsync(() => _ = LoadAsync(extensibility, CancellationToken.None, reload: true), CancellationToken.None).ConfigureAwait(false);
			} catch (Exception ex) {
				followsLanguage = 0;
				Console.Error.WriteLine("Chat does not follow the language of the IDE: " + ex.Message);
			}
		}
		if (localized != null && !reload)
			return;
		string[] keys = english.Keys.ToArray();
		string answer;
		try {
			answer = await extensibility.Shell().LocalizeAsync(string.Join(Separator, keys.Select(key => "${res:" + key + "}")), cancellationToken).ConfigureAwait(false);
		} catch (Exception ex) when (ex is not OperationCanceledException) {
			Console.Error.WriteLine("Chat could not read its translations: " + ex.Message);
			return;
		}
		localized = Merge(keys, answer.Split(Separator));
	}

	/// <summary>
	/// The IDE's answer by key: a part that is still a <c>${res:...}</c> reference (the IDE does not know the key) or
	/// an answer with the wrong number of parts leaves English.
	/// </summary>
	internal static IReadOnlyDictionary<string, string> Merge(IReadOnlyList<string> keys, IReadOnlyList<string> parts)
	{
		var texts = new Dictionary<string, string>(StringComparer.Ordinal);
		if (parts.Count != keys.Count)
			return texts;
		for (int i = 0; i < keys.Count; i++) {
			if (parts[i].Length > 0 && !parts[i].Contains("${res:", StringComparison.Ordinal))
				texts[keys[i]] = parts[i];
		}
		return texts;
	}

	static IReadOnlyDictionary<string, string> LoadEnglish()
	{
		using var stream = typeof(ChatStrings).Assembly.GetManifestResourceStream("OpenDevelop.Chat.string-resources.json")
			?? throw new InvalidOperationException("OpenDevelop.Chat.string-resources.json is not embedded.");
		return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>();
	}
}
