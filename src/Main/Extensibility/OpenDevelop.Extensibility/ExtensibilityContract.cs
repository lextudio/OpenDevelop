using System;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// The version of this API, as opposed to the product version the assembly carries. An extension runs on an IDE
	/// whose contract has the same major version and at least the minor version it was built against: a minor version
	/// only adds, a major version may remove or change. The IDE declares it as the add-in identity
	/// <see cref="AddInIdentity"/>, and every generated manifest depends on it, so the add-in manager disables an
	/// extension that needs a newer contract and says why, before any of its code is loaded.
	/// </summary>
	public static class ExtensibilityContract
	{
		/// <summary>The designer contributions: not settled yet.</summary>
		internal const string DesignersDiagnosticId = "ODEXT001";

		/// <summary>The IDE's side of this API (the Hosting namespace and some members elsewhere): public only because the IDE is
		/// other assemblies, and free to change in any version.</summary>
		internal const string HostDiagnosticId = "ODEXT002";

		/// <summary>OpenDevelop's own API: VisualStudio.Extensibility has nothing like it, so its shape is not settled by a
		/// model, and it can change in any version until it is promoted (doc/technotes/keystone-remoting.md).</summary>
		internal const string OpenDevelopOnlyDiagnosticId = "ODEXT003";

		internal const string ExperimentalUrl = "https://opendevelop.net/extensibility/concepts#experimental-api";

		/// <summary>The add-in identity under which the IDE declares the contract version.</summary>
		public const string AddInIdentity = "OpenDevelop.Extensibility";

		/// <summary>Bump the minor version when adding API, the major version when removing or changing it.</summary>
		public static Version Version { get; } = new Version(1, 1);

		/// <summary>The dependency range a manifest built against this contract declares: same major, at least this minor.</summary>
		/// <remarks>The add-in manager parses each end with <see cref="System.Version"/>, so the upper end needs a minor part.</remarks>
		public static string DependencyRange => $"{Version.Major}.{Version.Minor}-{Version.Major}.{int.MaxValue}";
	}
}
