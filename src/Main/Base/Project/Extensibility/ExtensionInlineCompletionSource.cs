using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// An extension's <see cref="InlineCompletionSource"/>, which may run in the extension's own process, as the editor's
	/// ghost text provider sees it.
	/// </summary>
	public sealed class ExtensionInlineCompletionSource
	{
		/// <summary>The AddIn tree path of the InlineCompletionSource codons.</summary>
		public const string AddInPath = "/SharpDevelop/ViewContent/TextEditor/InlineCompletionSources";

		/// <summary>Asks a source; installed at startup next to the quick info factory.</summary>
		public static Func<Type, TextDocumentSnapshot, int, CancellationToken, Task<string>> CompletionFactory { get; set; }

		readonly Func<Type> findType;
		readonly string[] extensions;
		readonly string fileNamePattern;

		public ExtensionInlineCompletionSource(string id, string displayName, Func<Type> findType, string extensions, string fileNamePattern)
		{
			Id = id ?? throw new ArgumentNullException(nameof(id));
			DisplayName = string.IsNullOrEmpty(displayName) ? id : displayName;
			this.findType = findType ?? throw new ArgumentNullException(nameof(findType));
			this.extensions = (extensions ?? string.Empty).Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
			this.fileNamePattern = fileNamePattern;
		}

		/// <summary>The codon id: what Tools &gt; Options stores to pick this source.</summary>
		public string Id { get; }

		public string DisplayName { get; }

		/// <summary>Whether the source completes <paramref name="fileName"/>.</summary>
		public bool AppliesTo(string fileName)
			=> SDExtensibilityHost.IsDocumentFile(fileName) && TextEditorExtensionDoozer.CanAttach(extensions, fileNamePattern, fileName);

		/// <summary>The text to insert at <paramref name="position"/>; null for none.</summary>
		public async Task<string> GetInlineCompletionAsync(string fileName, string text, int position, CancellationToken cancellationToken)
		{
			var factory = CompletionFactory ?? throw new InvalidOperationException("The extensibility host is not running.");
			string completion = await factory(findType(), new TextDocumentSnapshot(fileName, text), position, cancellationToken).ConfigureAwait(false);
			return string.IsNullOrEmpty(completion) ? null : completion;
		}

		/// <summary>Every installed source.</summary>
		public static IReadOnlyList<ExtensionInlineCompletionSource> All
			=> AddInTree.BuildItems<ExtensionInlineCompletionSource>(AddInPath, null, false);

		/// <summary>
		/// The source for <paramref name="fileName"/>: the one whose id is <paramref name="preferredId"/> when it applies,
		/// otherwise the first that applies; null when none does.
		/// </summary>
		public static ExtensionInlineCompletionSource Find(string fileName, string preferredId)
		{
			var candidates = All.Where(s => s.AppliesTo(fileName)).ToList();
			return candidates.FirstOrDefault(s => string.Equals(s.Id, preferredId, StringComparison.Ordinal)) ?? candidates.FirstOrDefault();
		}
	}

	/// <summary>Creates the editor's view of an extension's inline completion source.</summary>
	/// <attribute name="class" use="required">Name of the InlineCompletionSource class.</attribute>
	/// <attribute name="displayName" use="optional">The name shown in Tools &gt; Options.</attribute>
	/// <attribute name="extensions" use="required">Semicolon-separated file extensions; empty for every file.</attribute>
	/// <attribute name="fileNamePattern" use="optional">A regular expression for more files, matched against the path.</attribute>
	/// <usage>Only in /SharpDevelop/ViewContent/TextEditor/InlineCompletionSources</usage>
	/// <returns>An ExtensionInlineCompletionSource.</returns>
#pragma warning disable OD0001 // The IDE's own codon, written by the manifest generator.
	public sealed class InlineCompletionSourceDoozer : IDoozer
#pragma warning restore OD0001
	{
		public bool HandleConditions => false;

		public object BuildItem(BuildItemArgs args)
		{
			Codon codon = args.Codon;
			return new ExtensionInlineCompletionSource(
				codon.Id, codon.Properties["displayName"],
				() => codon.AddIn.FindType(codon["class"]) ?? throw new InvalidOperationException("Cannot find the class of inline completion source " + codon.Id),
				codon.Properties["extensions"], codon.Properties["fileNamePattern"]);
		}
	}
}
