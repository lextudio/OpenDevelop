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

// The live-editor-caret path deliberately uses only language-service DTOs. In particular it must
// never put an ISymbol into /SharpDevelop/EntityContextMenu: that menu is built on the IDE side
// and therefore must work when Roslyn lives in Roslyn.Host. The IMemberModel path is untouched -
// that's SharpDevelop's separate background project-content model (bookmarks etc.), not part of
// the editor/host boundary.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.LanguageServices;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Editor.Commands
{
	/// <summary>
	/// The commands of an entity's declaring type, in a submenu of the entity's context menu.
	/// </summary>
	[Contribution]
	public sealed class DeclaringTypeSubMenuBuilder : DynamicCommandAnchor
	{
		readonly struct CaretKey : IEquatable<CaretKey>
		{
			public CaretKey(string fileName, int offset, string version)
			{
				FileName = fileName;
				Offset = offset;
				Version = version;
			}

			public string FileName { get; }
			public int Offset { get; }
			public string Version { get; }
			public bool Equals(CaretKey other) => Offset == other.Offset
				&& string.Equals(FileName, other.FileName, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(Version, other.Version, StringComparison.Ordinal);
			public override bool Equals(object obj) => obj is CaretKey other && Equals(other);
			public override int GetHashCode() =>
				(StringComparer.OrdinalIgnoreCase.GetHashCode(FileName ?? string.Empty), Offset, Version ?? string.Empty).GetHashCode();
		}

		static readonly object cacheLock = new object();
		static readonly Dictionary<CaretKey, DeclaringTypeMenuContext> cache = new Dictionary<CaretKey, DeclaringTypeMenuContext>();
		static readonly HashSet<CaretKey> inFlight = new HashSet<CaretKey>();

		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Declaring type") {
			Placements = [CommandPlacement.KnownPlacements.EntityContextMenu.WithInsertPosition(insertAfter: "ExtractInterface").WithPriority(60)],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext clientContext)
		{
			object owner = SDExtensibilityHost.CallerOf(clientContext);
			if (owner is IMemberModel memberModel) {
				// Menu is directly created from a member model (e.g. bookmarks etc.)
				ITypeDefinition declaringType = memberModel.Resolve()?.DeclaringTypeDefinition;
				return declaringType == null ? [] : Submenu(declaringType.Name, declaringType, declaringType.Kind switch {
					TypeKind.Interface => "Icons.16x16.Interface",
					TypeKind.Struct => "Icons.16x16.Struct",
					TypeKind.Enum => "Icons.16x16.Enum",
					TypeKind.Delegate => "Icons.16x16.Delegate",
					_ => "Icons.16x16.Class",
				});
			}

			// This is the recursive call made while creating the submenu. The DTO still lets the commands'
			// conditions decide type/member visibility, without re-entering us.
			if (owner is DeclaringTypeMenuContext)
				return [];

			var editor = owner as ITextEditor ?? SD.GetActiveViewContentService<ITextEditor>();
			if (editor == null || editor.FileName == null)
				return [];
			var key = new CaretKey(editor.FileName.ToString(), editor.Caret.Offset, editor.Document.Version?.ToString());
			lock (cacheLock) {
				if (cache.TryGetValue(key, out DeclaringTypeMenuContext context))
					return Submenu(context.Name, context, "Icons.16x16.Class");
				BeginPopulate(editor, key);
				return [];
			}
		}

		static IReadOnlyList<DynamicMenuItem> Submenu(string name, object owner, string icon)
			=> [new DynamicSubmenu("${res:SharpDevelop.Refactoring.DeclaringType}: " + name.Replace("&", "&&"),
				[DynamicMenuItem.CommandsAt(CommandPlacement.KnownPlacements.EntityContextMenu, owner)]) { IconName = icon }];

		static void BeginPopulate(ITextEditor editor, CaretKey key)
		{
			if (!inFlight.Add(key))
				return;
			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null || !registry.TryGetService(editor.FileName, out var service)) {
				inFlight.Remove(key);
				return;
			}
			string text = editor.Document.Text;
			Task.Run(async () => {
				DeclaringTypeMenuContext result = null;
				try {
					var id = new DocumentId(key.FileName);
					await service.UpsertDocumentAsync(id, text, CancellationToken.None).ConfigureAwait(false);
					var kind = await service.GetSymbolKindAsync(id, key.Offset, CancellationToken.None).ConfigureAwait(false);
					var typeName = kind?.IsMember == true
						? await service.GetContainingTypeNameAsync(id, key.Offset, CancellationToken.None).ConfigureAwait(false)
						: null;
					if (!string.IsNullOrEmpty(typeName))
						result = new DeclaringTypeMenuContext(typeName, kind);
				} catch (Exception ex) {
					LoggingService.Debug("DeclaringTypeSubMenu: language-service query failed. " + ex.Message);
				} finally {
					lock (cacheLock) {
						inFlight.Remove(key);
						if (result != null) {
							if (cache.Count >= 64) cache.Clear();
							cache[key] = result;
						}
					}
				}
			});
		}
	}

	/// <summary>
	/// Serializable-in-spirit menu state: no backend object or Roslyn symbol crosses into the UI.
	/// The commands in EntityContextMenu resolve the active caret through ILanguageService when run.
	/// </summary>
	public sealed class DeclaringTypeMenuContext
	{
		public DeclaringTypeMenuContext(string name, SymbolKindInfo symbolKind)
		{
			Name = name;
			SymbolKind = symbolKind;
		}
		public string Name { get; }
		public SymbolKindInfo SymbolKind { get; }
	}
}
