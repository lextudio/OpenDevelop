#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using RoslynCompletionItem = Microsoft.CodeAnalysis.Completion.CompletionItem;
using RoslynTextChange = Microsoft.CodeAnalysis.Text.TextChange;
using RoslynTextSpan = Microsoft.CodeAnalysis.Text.TextSpan;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	// ILanguageServerFeatures for C# and Visual Basic. Roslyn's own services for parameter help, hints, highlights and outlining are
	// internal, so these build on its public API: the syntax trees, the semantic model and SymbolFinder.
	partial class CSharpVBLanguageService : ILanguageServerFeatures
	{
		// Only where Roslyn itself would open a list: GetCompletionsAsync passes the character on, and Roslyn decides. Not '(':
		// Roslyn's answer there is everything in scope, whose first item the ')' typed next would insert.
		// Constants, so that the client of the host process reads them without loading Roslyn.
		public const string CompletionTriggers = ". #<>[:\"=";
		public const string SignatureTriggers = "(,[";
		public const string FormattingTriggers = ";}";

		public IReadOnlyCollection<char> CompletionTriggerCharacters { get; } = CompletionTriggers.ToCharArray();
		public IReadOnlyCollection<char> SignatureTriggerCharacters { get; } = SignatureTriggers.ToCharArray();
		public IReadOnlyCollection<char> FormattingTriggerCharacters { get; } = FormattingTriggers.ToCharArray();

		#region Completion
		// The lists handed out last, so that an item can be completed with the document it was computed for. One is enough for an
		// editor; a few more keep two editors, or a list replaced while its item is being inserted, out of each other's way.
		const int RememberedCompletionLists = 4;
		readonly Queue<(int Id, Document Document, IReadOnlyList<RoslynCompletionItem> Items)> _completionLists = new();
		int _completionListId;

		int RememberCompletions(Document document, IReadOnlyList<RoslynCompletionItem> items)
		{
			lock (_completionLists) {
				if (_completionLists.Count == RememberedCompletionLists)
					_completionLists.Dequeue();
				_completionLists.Enqueue((++_completionListId, document, items));
				return _completionListId;
			}
		}

		public Task<CompletionResult> GetCompletionsAsync(DocumentId documentId, int offset, char typedCharacter, CancellationToken cancellationToken)
			=> GetCompletionsAsync(documentId, offset, (char?)typedCharacter, cancellationToken);

		public async Task<CompletionItem> ResolveCompletionAsync(CompletionItem item, CancellationToken cancellationToken)
			=> (item.ResolveId is { } id ? await ResolveCompletionAsync(id, cancellationToken) : null) ?? item;

		/// <summary>The item with its description and the text it really inserts; null when its list is forgotten.</summary>
		public async Task<CompletionItem?> ResolveCompletionAsync(string resolveId, CancellationToken cancellationToken)
		{
			using var interaction = _interactive.Enter();
			var parts = resolveId.Split(':');
			if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int listId)
				|| !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int index))
				return null;
			Document document;
			RoslynCompletionItem item;
			lock (_completionLists) {
				var list = _completionLists.FirstOrDefault(entry => entry.Id == listId);
				if (list.Document is null || index >= list.Items.Count)
					return null;
				(document, item) = (list.Document, list.Items[index]);
			}
			if (CompletionService.GetService(document) is not { } service)
				return null;

			var description = await service.GetDescriptionAsync(document, item, cancellationToken);
			var change = await service.GetChangeAsync(document, item, cancellationToken: cancellationToken);
			var text = await document.GetTextAsync(cancellationToken);
			// The change at the typed word is the item's text; others (a using directive) stand elsewhere. An item that writes
			// more than a word, such as an override, may come as many small changes: then they are taken as one.
			var main = change.TextChanges.FirstOrDefault(c => c.Span.Contains(item.Span) && c.NewText is not null);
			var others = change.TextChanges.Where(c => c != main).ToArray();
			if (main.NewText is null || others.Any(c => c.Span.OverlapsWith(main.Span)))
				(main, others) = (change.TextChange, Array.Empty<RoslynTextChange>());
			main = WithWholeLineEnds(text, main);

			string newText = main.NewText ?? string.Empty;
			int? caret = null;
			if (change.NewPosition is { } position) {
				int relative = position - main.Span.Start - others.Where(c => c.Span.End <= main.Span.Start).Sum(c => (c.NewText?.Length ?? 0) - c.Span.Length);
				if (relative >= 0 && relative < newText.Length)
					caret = relative;
			}
			if (UsesTabs(text) && newText.Contains('\n'))
				(newText, caret) = ToTabs(newText, caret, startsLine: text.Lines.GetLineFromPosition(main.Span.Start).Start == main.Span.Start);
			var tree = await document.GetSyntaxTreeAsync(cancellationToken);
			if (GetLineEndToKeep(document, tree, text) is { } lineEnd)
				(newText, caret) = WithLineEnd(newText, caret, lineEnd);
			return new CompletionItem(DisplayTextOf(item), newText, description?.Text, item.Tags.FirstOrDefault(), item.Tags.ToArray()) {
				FilterText = item.FilterText,
				SortText = SortTextOf(item),
				ReplacementSpan = ConvertLineSpan(text.Lines.GetLinePositionSpan(main.Span)),
				AdditionalEdits = others.Length == 0 ? null : others.Select(c => ConvertTextChange(text, c)).ToArray(),
				CaretOffset = caret,
				ResolveId = resolveId,
				LabelDescription = LabelDescriptionOf(item),
				IsDeprecated = IsDeprecated(item),
				DescriptionParts = description?.TaggedParts.Select(part => new QuickInfoPart(part.Tag, part.Text)).ToArray(),
			};
		}

		/// <summary>Generated code is indented with four spaces a level; the file it goes into uses tabs.</summary>
		static (string Text, int? Caret) ToTabs(string text, int? caret, bool startsLine)
		{
			var result = new System.Text.StringBuilder();
			int? moved = null;
			for (int i = 0, lineStart = startsLine ? 0 : -1; i <= text.Length; i++) {
				if (caret == i)
					moved = result.Length;
				if (i == text.Length)
					break;
				if (lineStart >= 0 && string.CompareOrdinal(text, i, "    ", 0, 4) == 0 && text.AsSpan(lineStart, i - lineStart).Trim(' ').IsEmpty) {
					result.Append('\t');
					if (caret > i && caret < i + 4)
						moved = result.Length;
					i += 3;
					continue;
				}
				result.Append(text[i]);
				if (text[i] == '\n')
					lineStart = i + 1;
			}
			return (result.ToString(), moved);
		}

		static string DisplayTextOf(RoslynCompletionItem item)
			=> item.DisplayTextPrefix + item.DisplayText + item.DisplayTextSuffix;

		// The namespace of a type that is not imported yet, for example.
		static string? LabelDescriptionOf(RoslynCompletionItem item) => item.InlineDescription.Length > 0 ? item.InlineDescription : null;

		/// <summary>The characters that take the item, or null when they are the list's.</summary>
		static string? CommitCharactersOf(RoslynCompletionItem item, ImmutableArray<char> defaults)
		{
			if (item.Rules.CommitCharacterRules.IsDefaultOrEmpty)
				return null;
			IEnumerable<char> characters = defaults;
			foreach (var rule in item.Rules.CommitCharacterRules)
				characters = rule.Kind switch {
					CharacterSetModificationKind.Add => characters.Union(rule.Characters),
					CharacterSetModificationKind.Remove => characters.Except(rule.Characters),
					_ => rule.Characters,
				};
			return string.Concat(characters);
		}

		static bool IsDeprecated(RoslynCompletionItem item) => item.Tags.Contains("Deprecated");

		// The list is ordered ordinally, and Roslyn's sort texts are meant to be compared without case.
		// In a cref they are names of metadata, "Console`000", and the sign would put the name behind all longer ones.
		static string SortTextOf(RoslynCompletionItem item) => item.SortText.ToUpperInvariant().Replace('`', ' ');
		#endregion

		#region Parameter help
		static readonly SymbolDisplayFormat SignatureFormat = SymbolDisplayFormat.MinimallyQualifiedFormat
			.WithMemberOptions(SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeRef)
			.AddParameterOptions(SymbolDisplayParameterOptions.IncludeDefaultValue | SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeExtensionThis);

		public async Task<SignatureHelpResult?> GetSignatureHelpAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
		{
			using var interaction = _interactive.Enter();
			if (await GetOrLoadDocumentAsync(documentId, cancellationToken) is not { } document
				|| await document.GetSyntaxRootAsync(cancellationToken) is not { } root || offset <= 0 || offset > root.FullSpan.End
				|| SyntaxFeatures.For(root.Language) is not { } syntax || syntax.FindCall(root, offset) is not { } call
				|| await document.GetSemanticModelAsync(cancellationToken) is not { } model)
				return null;

			var candidates = syntax.GetCandidates(model, call, cancellationToken)
				.Where(symbol => model.IsAccessible(offset, symbol is IMethodSymbol { ReducedFrom: { } reduced } ? reduced : symbol))
				.Distinct(SymbolEqualityComparer.Default).OfType<ISymbol>()
				.OrderBy(symbol => symbol.GetParameters().Length).ToArray();
			if (candidates.Length == 0)
				return null;

			var chosen = model.GetSymbolInfo(call.Node, cancellationToken).Symbol;
			int active = chosen is null ? -1 : Array.FindIndex(candidates, symbol => SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, chosen.OriginalDefinition));
			// The call being typed resolves to the overload for what is there so far; the parameter at the caret must exist.
			if (active < 0 || ParameterIndex(candidates[active], call) < 0 && call.ArgumentIndex > 0)
				active = Math.Max(0, Array.FindIndex(candidates, symbol => symbol.GetParameters().Length >= call.ArgumentCount && ParameterIndex(symbol, call) >= 0));
			return new SignatureHelpResult(candidates.Select(symbol => ToSignature(symbol, model, offset, call, cancellationToken)).ToArray(), active);
		}

		/// <summary>The parameter that takes the argument at the caret; negative when there is none.</summary>
		static int ParameterIndex(ISymbol symbol, CallSite call)
		{
			var parameters = symbol.GetParameters();
			if (call.ArgumentName is { } name)
				return parameters.IndexOf(parameters.FirstOrDefault(parameter => parameter.Name == name)!);
			return call.ArgumentIndex < parameters.Length ? call.ArgumentIndex : parameters.Length > 0 && parameters[^1].IsParams ? parameters.Length - 1 : -1;
		}

		static SignatureInfo ToSignature(ISymbol symbol, SemanticModel model, int offset, CallSite call, CancellationToken cancellationToken)
		{
			var parts = symbol.ToMinimalDisplayParts(model, offset, SignatureFormat);
			var label = string.Concat(parts.Select(part => part.ToString()));
			int index = ParameterIndex(symbol, call);
			var (start, length) = FindParameter(parts, index);
			var documentation = DocumentationText.Read(symbol, cancellationToken);
			return new SignatureInfo(label, documentation?.Summary, start, length,
				index >= 0 ? documentation?.Parameter(symbol.GetParameters()[index].Name) : null);
		}

		/// <summary>Where the parameter stands in the signature: between the top-level commas of its parameter list.</summary>
		static (int Start, int Length) FindParameter(ImmutableArray<SymbolDisplayPart> parts, int index)
		{
			if (index < 0)
				return default;
			int position = 0, depth = 0, current = 0, start = -1;
			bool named = false;
			for (int i = 0; i < parts.Length; position += parts[i++].ToString().Length) {
				string text = parts[i].ToString();
				bool open = text is "(" or "[" or "<" or "{", close = text is ")" or "]" or ">" or "}";
				if (start < 0) {
					// "List<int>.Add(int item)": the list opens right after the name, behind its type parameters.
					named |= parts[i].Symbol is IMethodSymbol or IPropertySymbol || parts[i].Kind is SymbolDisplayPartKind.MethodName or SymbolDisplayPartKind.PropertyName or SymbolDisplayPartKind.ExtensionMethodName
						|| text is "this" or "New" || i + 1 < parts.Length && parts[i].Kind is SymbolDisplayPartKind.ClassName or SymbolDisplayPartKind.StructName or SymbolDisplayPartKind.RecordClassName or SymbolDisplayPartKind.RecordStructName or SymbolDisplayPartKind.DelegateName && parts[i + 1].ToString() is "(";
					if (named && depth == 0 && text is "(" or "[" && parts[Math.Min(i + 1, parts.Length - 1)].ToString() != "Of") {
						start = position + text.Length;
						continue;
					}
				} else if (depth == 0 && (close || text == ",")) {
					if (current++ == index)
						return (start, position - start);
					if (close)
						return default;
					start = position + text.Length + 1; // ", "
				}
				depth += open ? 1 : close ? -1 : 0;
			}
			return default;
		}
		#endregion

		public async Task<IReadOnlyList<TextSpan>> GetDocumentHighlightsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
		{
			if (await GetOrLoadDocumentAsync(documentId, cancellationToken) is not { } document
				|| await FindSymbolInAsync(document, offset, cancellationToken) is not { } symbol
				|| await document.GetSyntaxTreeAsync(cancellationToken) is not { } tree)
				return Array.Empty<TextSpan>();
			var found = await SymbolFinder.FindReferencesAsync(symbol, document.Project.Solution, ImmutableHashSet.Create(document), cancellationToken);
			return found.SelectMany(reference => reference.Locations.Where(location => !location.IsImplicit).Select(location => location.Location)
					.Concat(reference.Definition.Locations))
				.Where(location => location.SourceTree == tree && location.SourceSpan.Length > 0)
				.Select(location => location.SourceSpan).Distinct().OrderBy(span => span.Start)
				.Select(span => ConvertLineSpan(tree.GetLineSpan(span, cancellationToken))).ToArray();
		}

		async Task<ISymbol?> FindSymbolInAsync(Document document, int offset, CancellationToken cancellationToken)
		{
			var text = await document.GetTextAsync(cancellationToken);
			if (offset < 0 || offset > text.Length || await document.GetSemanticModelAsync(cancellationToken) is not { } model)
				return null;
			return await SymbolFinder.FindSymbolAtPositionAsync(model, offset, _workspace, cancellationToken);
		}

		public async Task<IReadOnlyList<TextSpan>?> GetFoldingRangesAsync(DocumentId documentId, CancellationToken cancellationToken)
		{
			if (await GetOrLoadDocumentAsync(documentId, cancellationToken) is not { } document
				|| await document.GetSyntaxRootAsync(cancellationToken) is not { } root || SyntaxFeatures.For(root.Language) is not { } syntax)
				return null;
			var lines = (await document.GetTextAsync(cancellationToken)).Lines;
			return syntax.GetFoldings(root).Concat(GetTriviaFoldings(root, lines, syntax))
				.Where(span => lines.GetLineFromPosition(span.Start).LineNumber < lines.GetLineFromPosition(span.End).LineNumber)
				.OrderBy(span => span.Start).ThenByDescending(span => span.End).Distinct()
				.Select(span => ConvertLineSpan(lines.GetLinePositionSpan(span))).ToArray();
		}

		/// <summary>Regions, and comments over several lines. Each folds from the end of its first line, which stays readable.</summary>
		static IEnumerable<RoslynTextSpan> GetTriviaFoldings(SyntaxNode root, TextLineCollection lines, SyntaxFeatures syntax)
		{
			var regions = new Stack<int>();
			int first = -1, last = -1;
			foreach (var trivia in root.DescendantTrivia()) {
				var kind = syntax.Classify(trivia);
				if (kind == TriviaKind.RegionStart)
					regions.Push(lines.GetLineFromPosition(trivia.SpanStart).End);
				else if (kind == TriviaKind.RegionEnd && regions.TryPop(out int start))
					yield return RoslynTextSpan.FromBounds(start, lines.GetLineFromPosition(trivia.SpanStart).End);
				if (kind != TriviaKind.Comment)
					continue;
				var line = lines.GetLineFromPosition(trivia.SpanStart);
				if (!string.IsNullOrWhiteSpace(lines[line.LineNumber].Text!.ToString(RoslynTextSpan.FromBounds(line.Start, trivia.FullSpan.Start))))
					continue; // behind code
				int end = lines.GetLineFromPosition(Math.Max(trivia.SpanStart, trivia.FullSpan.End - 1)).LineNumber;
				if (first >= 0 && line.LineNumber == last + 1) {
					last = end;
					continue;
				}
				if (last > first)
					yield return RoslynTextSpan.FromBounds(lines[first].End, lines[last].End);
				(first, last) = (line.LineNumber, end);
			}
			if (last > first)
				yield return RoslynTextSpan.FromBounds(lines[first].End, lines[last].End);
		}

		public async Task<IReadOnlyList<InlayHint>> GetInlayHintsAsync(DocumentId documentId, CancellationToken cancellationToken)
		{
			if (await GetOrLoadDocumentAsync(documentId, cancellationToken) is not { } document
				|| await document.GetSemanticModelAsync(cancellationToken) is not { } model || SyntaxFeatures.For(model.Language) is not { } syntax)
				return Array.Empty<InlayHint>();
			var root = await model.SyntaxTree.GetRootAsync(cancellationToken);
			var lines = (await document.GetTextAsync(cancellationToken)).Lines;
			var hints = new List<(int Position, InlayHint Hint)>();
			foreach (var node in root.DescendantNodes()) {
				cancellationToken.ThrowIfCancellationRequested();
				if (syntax.IsLiteralArgument(node) && model.GetOperation(node, cancellationToken) is IArgumentOperation { ArgumentKind: ArgumentKind.Explicit, Parameter: { Name: { Length: > 1 } name } parameter }
					&& name != "value")
					Add(node.SpanStart, syntax.ParameterHint(name), paddingRight: true, parameter);
				else if (syntax.GetInferredVariable(node) is { } variable && model.GetDeclaredSymbol(variable.Node, cancellationToken) is ILocalSymbol { Type: { TypeKind: not TypeKind.Error, IsAnonymousType: false } type })
					Add(variable.End, syntax.TypeHint(type.ToMinimalDisplayString(model, variable.End)), paddingRight: false, type);
			}
			return hints.OrderBy(hint => hint.Position).Select(hint => hint.Hint).ToArray();

			void Add(int position, string text, bool paddingRight, ISymbol symbol)
			{
				var place = lines.GetLinePosition(position);
				hints.Add((position, new InlayHint(new TextPosition(place.Line + 1, place.Character + 1), text, false, paddingRight, symbol.ToDisplayString())));
			}
		}

		public Task<IReadOnlyList<DocumentLink>> GetDocumentLinksAsync(DocumentId documentId, CancellationToken cancellationToken)
			=> Task.FromResult<IReadOnlyList<DocumentLink>>(Array.Empty<DocumentLink>());

		public Task<string?> ResolveDocumentLinkAsync(DocumentLink link, CancellationToken cancellationToken) => Task.FromResult(link.Target);

		public Task NotifySavedAsync(string fileName) => Task.CompletedTask;

		#region Navigation
		/// <summary>Where the symbols are written, without the code a build or a Razor file generates for them.</summary>
		IReadOnlyList<NavigationTarget> SourceTargets(IEnumerable<ISymbol> symbols, Solution solution)
			=> symbols.SelectMany(symbol => symbol.Locations)
				.Where(location => location.IsInSource && !IsBuildGenerated(solution.GetDocumentId(location.SourceTree)))
				.Select(ConvertLocationToNavigationTarget)
				.Where(target => !string.IsNullOrEmpty(target.FileName))
				.DistinctBy(target => (target.FileName, target.Span)).ToArray();

		public async Task<IReadOnlyList<NavigationTarget>> GoToImplementationAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
		{
			if (await GetOrLoadDocumentAsync(documentId, cancellationToken) is not { } document
				|| await FindSymbolInAsync(document, offset, cancellationToken) is not { } symbol)
				return Array.Empty<NavigationTarget>();
			var solution = document.Project.Solution;
			var found = symbol switch {
				INamedTypeSymbol { TypeKind: TypeKind.Interface } type => await SymbolFinder.FindImplementationsAsync(type, solution, cancellationToken: cancellationToken),
				INamedTypeSymbol type => await SymbolFinder.FindDerivedClassesAsync(type, solution, cancellationToken: cancellationToken),
				_ when symbol.ContainingType?.TypeKind == TypeKind.Interface => await SymbolFinder.FindImplementationsAsync(symbol, solution, cancellationToken: cancellationToken),
				_ when symbol.IsAbstract || symbol.IsVirtual || symbol.IsOverride => await SymbolFinder.FindOverridesAsync(symbol, solution, cancellationToken: cancellationToken),
				_ => Enumerable.Empty<ISymbol>(),
			};
			// Abstract overrides implement nothing. What nothing implements further is its own implementation.
			var targets = SourceTargets(found.Where(candidate => candidate is INamedTypeSymbol || !candidate.IsAbstract), solution);
			return targets.Count > 0 || symbol is INamedTypeSymbol { TypeKind: TypeKind.Interface } || symbol.IsAbstract && symbol is not INamedTypeSymbol
				? targets : SourceTargets(new[] { symbol }, solution);
		}

		public async Task<IReadOnlyList<NavigationTarget>> GoToTypeDefinitionAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
		{
			if (await GetOrLoadDocumentAsync(documentId, cancellationToken) is not { } document
				|| await FindSymbolInAsync(document, offset, cancellationToken) is not { } symbol)
				return Array.Empty<NavigationTarget>();
			var type = symbol switch {
				ILocalSymbol local => local.Type,
				IParameterSymbol parameter => parameter.Type,
				IFieldSymbol field => field.Type,
				IPropertySymbol property => property.Type,
				IEventSymbol @event => @event.Type,
				IMethodSymbol { MethodKind: MethodKind.Constructor } constructor => constructor.ContainingType,
				IMethodSymbol method => method.ReturnType,
				ITypeSymbol named => named,
				_ => null,
			};
			while (type is IArrayTypeSymbol array)
				type = array.ElementType;
			if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var underlying] })
				type = underlying;
			return type is null ? Array.Empty<NavigationTarget>() : SourceTargets(new[] { type.OriginalDefinition }, document.Project.Solution);
		}

		public async Task<SymbolHierarchyResult?> GetCallHierarchyAsync(DocumentId documentId, int offset, bool incoming, CancellationToken cancellationToken)
		{
			if (await GetOrLoadDocumentAsync(documentId, cancellationToken) is not { } document
				|| await FindSymbolInAsync(document, offset, cancellationToken) is not { } symbol
				|| symbol is not (IMethodSymbol or IPropertySymbol or IEventSymbol or IFieldSymbol))
				return null;
			var solution = document.Project.Solution;
			var nodes = new List<SymbolNavigationNode>();
			if (incoming) {
				foreach (var caller in await SymbolFinder.FindCallersAsync(symbol, solution, cancellationToken))
					foreach (var location in caller.IsDirect ? caller.Locations : Enumerable.Empty<Location>())
						Add(caller.CallingSymbol, location);
			} else {
				foreach (var reference in symbol.DeclaringSyntaxReferences) {
					var declaration = await reference.GetSyntaxAsync(cancellationToken);
					if (solution.GetDocument(declaration.SyntaxTree) is not { } owner || await owner.GetSemanticModelAsync(cancellationToken) is not { } model)
						continue;
					foreach (var node in SyntaxFeatures.WholeDeclaration(declaration).DescendantNodes()) {
						IMethodSymbol? called = model.GetOperation(node, cancellationToken) switch {
							IInvocationOperation invocation when invocation.Syntax == node => invocation.TargetMethod,
							IObjectCreationOperation creation when creation.Syntax == node => creation.Constructor,
							_ => null,
						};
						called = called?.ReducedFrom ?? called?.OriginalDefinition;
						if (called?.Locations.FirstOrDefault(location => location.IsInSource) is { } location)
							Add(called, location);
					}
				}
			}
			return new SymbolHierarchyResult(FormatHierarchyName(symbol), nodes.DistinctBy(node => (node.Target.FileName, node.Target.Span)).ToArray());

			void Add(ISymbol other, Location location)
			{
				if (!location.IsInSource || IsBuildGenerated(solution.GetDocumentId(location.SourceTree)) || ConvertLocationToNavigationTarget(location) is not { FileName.Length: > 0 } target)
					return;
				nodes.Add(new SymbolNavigationNode(FormatHierarchyName(other), other.Kind.ToString(), target, container: other.ContainingType?.ToDisplayString()));
			}
		}

		const int MaximumWorkspaceSymbols = 200;

		public async Task<IReadOnlyList<SymbolNavigationNode>> FindWorkspaceSymbolsAsync(string query, CancellationToken cancellationToken)
		{
			if (string.IsNullOrWhiteSpace(query))
				return Array.Empty<SymbolNavigationNode>();
			var solution = _workspace.CurrentSolution;
			var found = await SymbolFinder.FindSourceDeclarationsWithPatternAsync(solution, query, SymbolFilter.TypeAndMember, cancellationToken);
			HashSet<Microsoft.CodeAnalysis.ProjectId> readOnly;
			lock (_documentLock)
				readOnly = _projectSnapshots.Where(entry => entry.Value.IsReadOnly && _projectsByKey.ContainsKey(entry.Key)).Select(entry => _projectsByKey[entry.Key]).ToHashSet();
			var ordered = found.Where(symbol => !symbol.IsImplicitlyDeclared && symbol is not IMethodSymbol { MethodKind: not MethodKind.Ordinary })
				// A project with several target frameworks has every symbol once for each.
				.SelectMany(symbol => SourceTargets(new[] { symbol }, solution).Take(1).Select(target => (Symbol: symbol, Target: target)))
				.DistinctBy(entry => (entry.Target.FileName, entry.Target.Span))
				.OrderBy(entry => Rank(entry.Symbol.Name)).ThenBy(entry => entry.Symbol.Name, StringComparer.OrdinalIgnoreCase)
				.ToLookup(entry => solution.GetDocumentIdsWithFilePath(entry.Target.FileName) is [var first, ..] && readOnly.Contains(first.ProjectId));
			// Each has its own share, so that a large decompiled assembly does not push the user's code out, nor the other way round.
			return ordered[false].Take(MaximumWorkspaceSymbols).Concat(ordered[true].Take(MaximumWorkspaceSymbols))
				.Select(entry => new SymbolNavigationNode(entry.Symbol.Name, entry.Symbol is INamedTypeSymbol type ? type.TypeKind.ToString() : entry.Symbol.Kind.ToString(), entry.Target,
					container: (entry.Symbol.ContainingType ?? (entry.Symbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? (ISymbol)ns : null))?.ToDisplayString()))
				.ToArray();

			int Rank(string name) => name.Equals(query, StringComparison.OrdinalIgnoreCase) ? 0 : name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
		}
		#endregion

		#region Formatting
		public Task<IReadOnlyList<TextEdit>> FormatOnTypeAsync(DocumentId documentId, int offset, char typedCharacter, CancellationToken cancellationToken)
			=> FormatOnTypeAsync(documentId, offset, typedCharacter, null, cancellationToken);

		public async Task<IReadOnlyList<TextEdit>> FormatOnTypeAsync(DocumentId documentId, int offset, char typedCharacter, TypingOptions? editor, CancellationToken cancellationToken)
		{
			using var interaction = _interactive.Enter();
			if (await GetOrLoadDocumentAsync(documentId, cancellationToken) is not { } document
				|| await document.GetSyntaxRootAsync(cancellationToken) is not { } root || offset <= 0 || offset > root.FullSpan.End
				|| SyntaxFeatures.For(root.Language)?.GetTypedConstruct(root, offset, typedCharacter) is not { } typed)
				return Array.Empty<TextEdit>();
			var text = await document.GetTextAsync(cancellationToken);
			// Its first line too, with the indentation in front; nothing behind what was typed.
			var span = RoslynTextSpan.FromBounds(text.Lines.GetLineFromPosition(typed.Start).Start, offset);
			var formatted = await Formatter.FormatAsync(document, span, await GetFormattingOptionsAsync(document, text, editor, cancellationToken), cancellationToken);
			return (await formatted.GetTextChangesAsync(document, cancellationToken))
				.Where(change => span.Contains(change.Span)).Select(change => ConvertTextChange(text, change)).ToArray();
		}

		/// <summary>The document's options. Where no .editorconfig decides, a file keeps its tabs and its line ends, its indentation has the
		/// editor's size, and one without any indentation yet gets the editor's kind.</summary>
		static async Task<Microsoft.CodeAnalysis.Options.OptionSet> GetFormattingOptionsAsync(Document document, SourceText text, TypingOptions? editor, CancellationToken cancellationToken)
		{
			Microsoft.CodeAnalysis.Options.OptionSet options = await document.GetOptionsAsync(cancellationToken);
			if (await document.GetSyntaxTreeAsync(cancellationToken) is not { } tree)
				return options;
			var config = document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(tree);
			string language = document.Project.Language;
			if (!config.TryGetValue("indent_style", out _)) {
				if (UsesTabs(text))
					options = options.WithChangedOption(FormattingOptions.UseTabs, language, true);
				else if (editor != null && !text.Lines.Any(line => line.Span.Length > 0 && text[line.Start] is ' ' or '\t'))
					options = options.WithChangedOption(FormattingOptions.UseTabs, language, editor.UseTabs);
			}
			if (editor is { IndentationSize: > 0 } && !config.TryGetValue("indent_size", out _) && !config.TryGetValue("tab_width", out _))
				options = options.WithChangedOption(FormattingOptions.IndentationSize, language, editor.IndentationSize)
					.WithChangedOption(FormattingOptions.TabSize, language, editor.IndentationSize);
			if (GetLineEndToKeep(document, tree, text) is { } lineEnd)
				options = options.WithChangedOption(FormattingOptions.NewLine, language, lineEnd);
			return options;
		}

		/// <summary>The line end new lines in the file need; null where Roslyn's own choice stands. Roslyn follows end_of_line of an
		/// .editorconfig, but without one writes the line end of the operating system, which would mix two kinds in one file. This is the
		/// one most lines have; with <paramref name="uniformOnly"/> null for a file that mixes them already.</summary>
		static string? GetLineEndToKeep(Document document, SyntaxTree? tree, SourceText text, bool uniformOnly = false)
		{
			if (tree != null && document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(tree).TryGetValue("end_of_line", out _))
				return null;
			int crlf = 0, lf = 0;
			foreach (var line in text.Lines) {
				int length = line.EndIncludingLineBreak - line.End;
				if (length == 2)
					crlf++;
				else if (length == 1 && text[line.End] == '\n')
					lf++;
			}
			if (crlf + lf == 0 || uniformOnly && crlf > 0 && lf > 0)
				return null;
			return crlf > lf ? "\r\n" : "\n";
		}

		/// <summary>The same change without half a line end at either side. Roslyn compares characters, so where its line end meets the
		/// other kind in the file, a change can replace only the CR of a CRLF, or put a CR in front of an LF that stays.</summary>
		static RoslynTextChange WithWholeLineEnds(SourceText text, RoslynTextChange change)
		{
			bool Splits(int position) => position > 0 && position < text.Length && text[position - 1] == '\r' && text[position] == '\n';
			int start = change.Span.Start, end = change.Span.End;
			string newText = change.NewText ?? string.Empty;
			if (end < text.Length && text[end] == '\n' && newText.EndsWith('\r'))
				newText = newText[..^1];
			if (start < end) {
				if (Splits(end))
					end--;
				if (Splits(start)) {
					start--;
					newText = "\r" + newText;
				}
			}
			return new RoslynTextChange(RoslynTextSpan.FromBounds(start, end), newText);
		}

		/// <summary>The text with every line ended by <paramref name="lineEnd"/>, and where the caret is in it.</summary>
		static (string Text, int? Caret) WithLineEnd(string text, int? caret, string lineEnd)
		{
			string Convert(string part) => part.Replace("\r\n", "\n").Replace("\n", lineEnd);
			return (Convert(text), caret is { } position ? Convert(text[..position]).Length : null);
		}

		static bool UsesTabs(SourceText text)
		{
			int tabs = 0, spaces = 0;
			foreach (var line in text.Lines) {
				if (line.Span.Length == 0)
					continue;
				if (text[line.Start] == '\t')
					tabs++;
				else if (text[line.Start] == ' ')
					spaces++;
			}
			return tabs > spaces;
		}
		#endregion
	}
}
