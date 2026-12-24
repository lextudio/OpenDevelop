// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

// The editor-caret path, including DeclaringTypeSubMenuBuilder's nested EntityContextMenu, goes
// through shared language-service DTOs. No live Roslyn symbol is accepted here. The IEntityModel path is untouched -
// IEntityModel/Dom.* is SharpDevelop's separate background project-content model (used by
// EntityBookmark/GotoDialog), not part of the ParserService/IParser resolve flow this rewrite targets.

using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System;
using ICSharpCode.Core;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Editor.Commands;

namespace ICSharpCode.SharpDevelop.Internal.ConditionEvaluators
{
	/// <summary>
	/// Condition evaluator checking the type of the symbol under the caret (if there is one).
	/// </summary>
#pragma warning disable OD0001 // The IDE's own AddIn tree: the generated manifests are read through it.
	public class SymbolTypeAtCaretConditionEvaluator : IConditionEvaluator
#pragma warning restore OD0001
	{
		public bool IsValid(object parameter, Condition condition)
		{
			if (parameter is IEntityModel) {
				return IsValidEntityModel((IEntityModel)parameter, condition);
			}

			var entity = parameter as IEntity;
			if (entity != null) {
				if (condition.Properties["projectonly"] == "true" && entity.Region.IsEmpty)
					return false;
				return MatchesRequestedType(condition,
					isMember: entity is IMember, isType: entity is ITypeDefinition, isNamespace: false, isLocal: false);
			}


			if (parameter is DeclaringTypeMenuContext declaringType)
				return MatchesSymbolKind(condition, declaringType.SymbolKind);

			var kind = GetSymbolKindAtCaret(parameter);
			if (kind == null)
				return false;

			if (condition.Properties["projectonly"] == "true" && !kind.HasSourceLocation)
				return false;

			return MatchesRequestedType(condition, isMember: kind.IsMember, isType: kind.IsType, isNamespace: kind.IsNamespace, isLocal: kind.IsLocal);
		}

		static bool MatchesSymbolKind(Condition condition, SymbolKindInfo kind)
		{
			if (kind == null || (condition.Properties["projectonly"] == "true" && !kind.HasSourceLocation))
				return false;
			return MatchesRequestedType(condition, kind.IsMember, kind.IsType, kind.IsNamespace, kind.IsLocal);
		}

		static SymbolKindInfo GetSymbolKindAtCaret(object parameter)
		{
			var editor = parameter as ITextEditor ?? SD.GetActiveViewContentService<ITextEditor>();
			if (editor?.Document == null || editor.FileName == null) // An editor that is closing has no document.
				return null;

			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null || !registry.TryGetService(editor.FileName, out var service))
				return null;

			var key = new CaretSymbolKey(editor.FileName.ToString(), editor.Caret.Offset, editor.Document.Version?.ToString());
			lock (symbolKindCacheLock) {
				if (symbolKindCache.TryGetValue(key, out var cached))
					return cached;
			}
			// Not computed yet: answer "no symbol" now and compute it off the UI thread for next
			// time. See the field comment for why this must never block here.
			BeginComputeSymbolKind(service, key, editor.Document.Text);
			return null;
		}

		/// <summary>
		/// Symbol kind per (file, caret offset, document version), computed off the UI thread.
		///
		/// This evaluator runs on **every context-menu build**, synchronously, on the UI thread -
		/// <see cref="IConditionEvaluator.IsValid"/> has no async form. It used to answer by
		/// blocking on two language-service calls (a full document upsert, then the symbol query),
		/// which is a freeze proportional to how long Roslyn takes, and would become a
		/// cross-process round trip once the language service moves out
		/// (doc/technotes/roslyn-host-process.md §5.1 names this the dominant risk).
		///
		/// Keying on the document version - not just the offset - is what keeps this correct: an
		/// edit produces a new version, so a stale kind can never be served for changed text. The
		/// cost of a miss is a menu item that stays hidden until the caret's kind has been
		/// computed, which is recoverable; a frozen UI is not.
		/// </summary>
		readonly struct CaretSymbolKey : IEquatable<CaretSymbolKey>
		{
			public CaretSymbolKey(string fileName, int offset, string documentVersion)
			{
				FileName = fileName;
				Offset = offset;
				DocumentVersion = documentVersion;
			}

			public string FileName { get; }
			public int Offset { get; }
			public string DocumentVersion { get; }

			public bool Equals(CaretSymbolKey other) =>
				Offset == other.Offset
				&& string.Equals(FileName, other.FileName, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(DocumentVersion, other.DocumentVersion, StringComparison.Ordinal);

			public override bool Equals(object obj) => obj is CaretSymbolKey other && Equals(other);

			public override int GetHashCode() =>
				(StringComparer.OrdinalIgnoreCase.GetHashCode(FileName ?? string.Empty), Offset, DocumentVersion ?? string.Empty).GetHashCode();
		}

		static readonly object symbolKindCacheLock = new object();
		static readonly Dictionary<CaretSymbolKey, SymbolKindInfo> symbolKindCache = new Dictionary<CaretSymbolKey, SymbolKindInfo>();
		static readonly HashSet<CaretSymbolKey> symbolKindInFlight = new HashSet<CaretSymbolKey>();
		const int SymbolKindCacheCapacity = 64;

		static void BeginComputeSymbolKind(LanguageServices.ILanguageService service, CaretSymbolKey key, string documentText)
		{
			lock (symbolKindCacheLock) {
				// One request per key: a context menu asks several conditions about the same caret.
				if (!symbolKindInFlight.Add(key))
					return;
			}
			Task.Run(async () => {
				SymbolKindInfo kind = null;
				try {
					var id = new DocumentId(key.FileName);
					await service.UpsertDocumentAsync(id, documentText, CancellationToken.None).ConfigureAwait(false);
					kind = await service.GetSymbolKindAsync(id, key.Offset, CancellationToken.None).ConfigureAwait(false);
				} catch (Exception ex) {
					LoggingService.Debug("SymbolTypeAtCaret: background symbol-kind query failed. " + ex.Message);
				}
				lock (symbolKindCacheLock) {
					symbolKindInFlight.Remove(key);
					if (symbolKindCache.Count >= SymbolKindCacheCapacity)
						symbolKindCache.Clear();
					symbolKindCache[key] = kind;
				}
			});
		}

		/// <summary>
		/// The kind of symbol <paramref name="parameter"/> (a context menu's owner) names, or the symbol at the active
		/// editor's caret: <c>type</c>, <c>member</c>, <c>namespace</c>, <c>local</c>, or empty when there is none or it is
		/// still being computed. The value of the extensibility key <c>Shell.SymbolKindAtCaret</c>.
		/// </summary>
		public static string SymbolKindOf(object parameter)
		{
			IEntity entity = parameter is IEntityModel model ? model.Resolve() : parameter as IEntity;
			if (entity != null)
				return entity is ITypeDefinition ? "type" : entity is IMember ? "member" : string.Empty;
			if (parameter is IEntityModel)
				return string.Empty;
			var kind = parameter is DeclaringTypeMenuContext declaringType ? declaringType.SymbolKind : GetSymbolKindAtCaret(parameter);
			if (kind == null)
				return string.Empty;
			return kind.IsType ? "type" : kind.IsMember ? "member" : kind.IsNamespace ? "namespace" : kind.IsLocal ? "local" : string.Empty;
		}

		static bool IsValidEntityModel(IEntityModel entityModel, Condition condition)
		{
			IEntity entity = entityModel.Resolve();
			if (entity == null)
				return false;
			if (condition.Properties["projectonly"] == "true" && entity.Region.IsEmpty)
				return false;
			return MatchesRequestedType(condition,
				isMember: entity is IMember,
				isType: entity is ITypeDefinition,
				isNamespace: false,
				isLocal: false);
		}

		static bool MatchesRequestedType(Condition condition, bool isMember, bool isType, bool isNamespace, bool isLocal)
		{
			string typesList = condition.Properties["type"];
			if (typesList == null)
				return false;
			foreach (string type in typesList.Split(',')) {
				switch (type.Trim()) {
					case "*":
						return true;
					case "member":
						if (isMember) return true;
						break;
					case "type":
						if (isType) return true;
						break;
					case "namespace":
						if (isNamespace) return true;
						break;
					case "local":
						if (isLocal) return true;
						break;
				}
			}
			return false;
		}
	}
}
