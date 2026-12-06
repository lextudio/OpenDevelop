using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Languages
{
	/// <summary>
	/// A language server the IDE starts for files with the given extensions: it then provides their completion, hover,
	/// diagnostics, formatting, outline and navigation through the IDE's own LSP client.
	/// </summary>
	/// <param name="LanguageId">The LSP language id, such as <c>blueprint</c>.</param>
	/// <param name="Extensions">The file name extensions with their dot, such as <c>.blp</c>.</param>
	/// <param name="Executable">The server program's full path.</param>
	/// <param name="Arguments">Its command-line arguments, such as <c>lsp</c>.</param>
	public sealed record LanguageServerRegistration(string LanguageId, IReadOnlyList<string> Extensions, string Executable, IReadOnlyList<string> Arguments)
	{
		static readonly Regex ExtensionPattern = new(@"^\.[A-Za-z0-9_+\-]+$", RegexOptions.CultureInvariant);

		internal void Validate()
		{
			if (string.IsNullOrWhiteSpace(LanguageId))
				throw new ArgumentException("A language server needs a language id.");
			if (Extensions == null || Extensions.Count == 0 || Extensions.Any(e => e == null || !ExtensionPattern.IsMatch(e)))
				throw new ArgumentException("A language server needs file name extensions that start with a dot, such as \".blp\".");
			if (string.IsNullOrWhiteSpace(Executable) || !System.IO.Path.IsPathFullyQualified(Executable))
				throw new ArgumentException("A language server's executable must be a full path: " + Executable);
			if (Arguments == null || Arguments.Any(a => a == null))
				throw new ArgumentException("A language server's arguments cannot be null.");
		}
	}

	/// <summary>Language features the extension provides to the IDE's editors.</summary>
	public sealed class LanguagesExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal LanguagesExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>
		/// Starts serving files with the registration's extensions from its language server, for the rest of the IDE session
		/// (typically from a <c>RunAtStartup</c> command, after finding the server program). A later registration for the
		/// same extension replaces it. Declare the extensions as a <c>FileType</c> with <c>UsesLanguageServer</c> so the
		/// editor asks the server for completion and the outline.
		/// </summary>
		public Task RegisterLanguageServerAsync(LanguageServerRegistration registration, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(registration);
			registration.Validate();
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.RegisterLanguageServerAsync(registration, cancellationToken);
		}
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Languages;

	public static class LanguagesExtensibilityExtensions
	{
		/// <summary>The languages area of the IDE API.</summary>
		public static LanguagesExtensibility Languages(this OpenDevelopExtensibility extensibility)
		{
			ArgumentNullException.ThrowIfNull(extensibility);
			return new LanguagesExtensibility(extensibility);
		}
	}
}
