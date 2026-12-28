using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.Translations;

/// <summary>What an agent is asked once: how to answer, and what.</summary>
public sealed record TextGenerationRequest(string Instructions, string Prompt);

/// <summary>The answer, and what it used; null when the agent did not say.</summary>
public sealed record TextGenerationResult(string Text, long? InputTokens, long? OutputTokens);

/// <summary>Who answers; the model is empty for the agent's own default.</summary>
public sealed record TextGenerationAgent(string Name, string Model);

/// <summary>The service <see cref="MachineTranslation.ServiceName"/> of the Chat add-in, whose interface this is a copy of.</summary>
public interface ITextGenerationService
{
	Task<TextGenerationAgent> GetAgentAsync(CancellationToken cancellationToken);
	Task<TextGenerationResult> GenerateAsync(TextGenerationRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Translates the listed untranslated entries with an agent. It asks for as little as it can: a source that the file
/// already translates is copied, the same source is asked for once, many go into one request, each as a number and its
/// text, and only an answer the checks refuse is asked for again, once. Every translation it makes waits to be confirmed.
/// </summary>
public sealed class MachineTranslation
{
	public const string ServiceName = "OpenDevelop.Chat.TextGeneration";
	public static readonly Version ServiceVersion = new Version(1, 0);

	/// <summary>The agent that translates, as the files name it.</summary>
	public string Tool { get; set; } = "";

	/// <summary>The size of one request. An agent adds its own instructions to each, so few large ones cost less; a larger one
	/// takes long to answer, and is lost whole when it fails.</summary>
	internal const int MaxTexts = 100, MaxCharacters = 6000;

	internal const string Instructions = "You translate the texts of a program's user interface. Use the words that programs in the target language use, "
		+ "and be as short as the source. Keep placeholders such as {0}, %s and ${Name}, markup, line breaks and spaces at either end. "
		+ "A letter after & is an access key: give the translation one if, and only if, the source has one. Do not use tools. "
		+ "Reply with only a JSON object that maps each number to its translation, a string.";

	static readonly JsonSerializerOptions Json = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

	sealed class Text
	{
		public string Source = "", Name = "", Problem = "";
		public readonly List<string> Keys = new();
		public bool HasPrintfPlaceholders;
	}

	readonly TranslatorModel model;
	readonly string language;
	readonly Dictionary<string, string> known = new(StringComparer.Ordinal);
	readonly List<Text> texts = new();

	/// <summary>Plans the translation of the entries listed now.</summary>
	public MachineTranslation(TranslatorModel model, string language)
	{
		this.model = model;
		this.language = language;
		// In a resource file the context is only a name, so that the same source may be translated alike; gettext's tells texts apart.
		string Group(TranslatorRow row) => model.ComparesEntries ? row.Entry.MsgId : row.Id;
		var existing = !model.ComparesEntries ? new Dictionary<string, string>() : model.AllRows
			.Where(r => !r.IsReadOnly && r.State == TranslationState.Translated && !r.Problems.Any(p => p.IsError))
			.GroupBy(r => r.Entry.MsgId, StringComparer.Ordinal)
			.ToDictionary(g => g.Key, g => g.GroupBy(r => r.Translation, StringComparer.Ordinal).OrderByDescending(t => t.Count()).First().Key, StringComparer.Ordinal);
		foreach (var group in model.VisibleRows.Where(r => !r.IsReadOnly && r.SupportsFuzzy && r.State == TranslationState.Untranslated && !string.IsNullOrWhiteSpace(r.Entry.MsgId)).GroupBy(Group, StringComparer.Ordinal)) {
			string source = group.First().Entry.MsgId;
			string? copy = existing.TryGetValue(source, out var translation) ? translation
				: TranslationGlossary.PlainText(source).Any(char.IsLetter) ? null : source;
			if (copy != null) {
				foreach (var row in group) known[row.Id] = copy;
				continue;
			}
			// A name is often longer than its text, and only a short text needs it.
			bool isShort = source.Length <= 20 && !source.Trim().Contains(' ');
			var text = new Text { Source = source, Name = !model.ComparesEntries || isShort ? group.First().Context : "" };
			// Gettext has no checks of its own in the model, and other forms of placeholders.
			text.HasPrintfPlaceholders = !model.ComparesEntries && group.All(r => !r.Entry.Flags.Contains("no-c-format"));
			text.Keys.AddRange(group.Select(r => r.Id));
			texts.Add(text);
		}
		var requests = Requests(texts).ToList();
		RequestCount = requests.Count;
		// Short texts with their numbers and quotes: about 3 characters a token, and an answer of 2, with 8 tokens around each.
		EstimatedTokens = requests.Sum(r => (Instructions.Length + Prompt(r).Length) / 3 + r.Sum(t => t.Source.Length / 2 + 8));
	}

	/// <summary>How many entries get a translation, how many of them without asking, and for how many texts the agent is asked.</summary>
	public int EntryCount => known.Count + texts.Sum(t => t.Keys.Count);
	public int CopiedCount => known.Count;
	public int TextCount => texts.Count;
	public int RequestCount { get; }
	/// <summary>A rough number of tokens, without those that the agent adds to each request.</summary>
	public int EstimatedTokens { get; }

	/// <summary>What was done so far: entries translated, and the tokens the agent reported.</summary>
	public int TranslatedCount { get; private set; }
	public long InputTokens { get; private set; }
	public long OutputTokens { get; private set; }

	/// <summary>Asks for the translations, one request after the other, and sets each one's as soon as it has answered.</summary>
	/// <param name="generate">Asks the agent.</param>
	/// <param name="onModelThread">Runs an action where the model may be used.</param>
	/// <param name="generate">The agent.</param>
	/// <param name="onModelThread">Runs what changes the model.</param>
	/// <param name="cancellationToken">Stops it; what is translated stays.</param>
	public async Task RunAsync(Func<TextGenerationRequest, CancellationToken, Task<TextGenerationResult>> generate, Func<Action, Task> onModelThread, CancellationToken cancellationToken)
	{
		if (known.Count > 0) await onModelThread(() => Set(known)).ConfigureAwait(false);
		foreach (var request in Requests(texts)) {
			var again = await AskAsync(request, false).ConfigureAwait(false);
			if (again.Count > 0) await AskAsync(again, true).ConfigureAwait(false);
		}

		// Gives the texts to ask for again.
		async Task<List<Text>> AskAsync(List<Text> request, bool isLast)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var result = await generate(new TextGenerationRequest(Instructions, Prompt(request)), cancellationToken).ConfigureAwait(false);
			InputTokens += result.InputTokens ?? 0;
			OutputTokens += result.OutputTokens ?? 0;
			cancellationToken.ThrowIfCancellationRequested();
			var answers = Parse(result.Text);
			var again = new List<Text>();
			await onModelThread(() => {
				var accepted = new Dictionary<string, string>(StringComparer.Ordinal);
				for (int i = 0; i < request.Count; i++) {
					var text = request[i];
					if (!answers.TryGetValue(i + 1, out var answer) || string.IsNullOrWhiteSpace(answer)) {
						again.Add(text);
						continue;
					}
					var problems = Check(text, answer);
					// A wrong term or access key is asked for once more, then left to the person who checks the translation.
					var wrong = problems.Where(p => p.IsError || p.Kind == TranslationProblemKind.MissingPlaceholder
						|| !isLast && p.Kind is TranslationProblemKind.Terminology or TranslationProblemKind.MissingAccessKey or TranslationProblemKind.ExtraAccessKey).ToList();
					if (wrong.Count > 0) {
						text.Problem = string.Join("; ", wrong.Select(p => (p.Kind + " " + p.Detail).Trim()));
						again.Add(text);
					} else {
						foreach (var key in text.Keys) accepted[key] = answer;
					}
				}
				Set(accepted);
			}).ConfigureAwait(false);
			return again;
		}
	}

	IEnumerable<TranslationProblem> Check(Text text, string answer)
	{
		if (model.ComparesEntries) return model.CheckText(text.Source, answer);
		var problems = TranslationChecker.Check(text.Source, answer);
		return !text.HasPrintfPlaceholders || PoAnalyzer.SamePlaceholders(text.Source, answer) ? problems
			: problems.Append(new TranslationProblem(TranslationProblemKind.MissingPlaceholder, PoAnalyzer.DescribePlaceholders(text.Source)));
	}

	// The file may have been loaded again, or an entry translated by hand, since the plan was made.
	void Set(Dictionary<string, string> translations) => model.Edit(() => {
		foreach (var row in model.AllRows)
			// Without a fuzzy state nothing could say that the translation is to be confirmed.
			if (!row.IsReadOnly && row.SupportsFuzzy && row.State == TranslationState.Untranslated && translations.TryGetValue(row.Id, out var translation)) {
				row.Suggest(translation, Tool);
				TranslatedCount++;
			}
	});

	static IEnumerable<List<Text>> Requests(IEnumerable<Text> texts)
	{
		var request = new List<Text>();
		int characters = 0;
		foreach (var text in texts) {
			if (request.Count == MaxTexts || request.Count > 0 && characters + text.Source.Length > MaxCharacters) {
				yield return request;
				request = new List<Text>();
				characters = 0;
			}
			request.Add(text);
			characters += text.Source.Length;
		}
		if (request.Count > 0) yield return request;
	}

	string Prompt(List<Text> request)
	{
		var prompt = new StringBuilder("Translate to ").Append(language).Append('.');
		var terms = model.Glossary.TermsIn(request.Select(t => t.Source)).Where(t => t.Translations.Count + t.Avoided.Count > 0).ToList();
		if (terms.Count > 0) prompt.Append(" Use these terms:");
		foreach (var term in terms) {
			prompt.Append('\n').Append(term.Source).Append(" = ").Append(string.Join(" | ", term.Suggested));
			if (term.Avoided.Count > 0) prompt.Append(" (not: ").Append(string.Join(" | ", term.Avoided)).Append(')');
		}
		if (request.Any(t => t.Name.Length > 0 || t.Problem.Length > 0)) prompt.Append("\nAn array is the text, where it is used, and what was wrong with the last answer: translate only the text.");
		prompt.Append("\n{");
		for (int i = 0; i < request.Count; i++) {
			var text = request[i];
			object value = text.Problem.Length > 0 ? new[] { text.Source, text.Name, text.Problem } : text.Name.Length > 0 ? new[] { text.Source, text.Name } : text.Source;
			prompt.Append(i > 0 ? ",\n\"" : "\"").Append(i + 1).Append("\":").Append(JsonSerializer.Serialize(value, value.GetType(), Json));
		}
		return prompt.Append('}').ToString();
	}

	/// <summary>The answers by number; what is no JSON object, or no text in it, counts as no answer.</summary>
	internal static Dictionary<int, string> Parse(string answer)
	{
		var result = new Dictionary<int, string>();
		int start = answer.IndexOf('{'), end = answer.LastIndexOf('}');
		if (start < 0 || end < start) return result;
		try {
			using var document = JsonDocument.Parse(answer.Substring(start, end - start + 1));
			foreach (var property in document.RootElement.EnumerateObject()) {
				// An agent may answer an array with an array, whose first text is the translation.
				var value = property.Value.ValueKind == JsonValueKind.Array && property.Value.GetArrayLength() > 0 ? property.Value[0] : property.Value;
				if (int.TryParse(property.Name, out int number) && value.ValueKind == JsonValueKind.String)
					result[number] = value.GetString()!;
			}
		} catch (JsonException) {
		}
		return result;
	}
}
