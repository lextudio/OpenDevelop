using ICSharpCode.SharpDevelop.LanguageServices;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// The state of the workspace the shown diagnostics were computed in, once the file's project was loaded. A recheck in the
	/// same state would only repeat them, which costs minutes of computing in a large solution.
	/// </summary>
	sealed class SettledDiagnostics
	{
		ILanguageService? service;
		long revision;

		public bool AreCurrent(ILanguageService service) => ReferenceEquals(this.service, service) && revision == service.GetWorkspaceRevision();

		/// <param name="revision">Taken before the diagnostics were asked for. Services without revisions say 0, so nobody knows whether
		/// another answer would be different.</param>
		public void Set(ILanguageService service, long revision, DocumentReadiness readiness)
		{
			this.service = revision != 0 && readiness == DocumentReadiness.Ready ? service : null;
			this.revision = revision;
		}

		public void Forget() => service = null;
	}
}
