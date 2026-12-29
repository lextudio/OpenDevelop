using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// MSBuild project SDKs that add-ins ship, such as the Python Binding's <c>OpenDevelop.Python.Sdk</c>: an add-in puts
	/// one in <c>Sdks/&lt;Name&gt;/Sdk/</c> beside its manifest. The IDE lists those <c>Sdks</c> folders in
	/// <see cref="VariableName"/>, and OpenDevelop.Addin.SdkResolver resolves <c>Sdk="&lt;Name&gt;"</c> from them, in this
	/// process's evaluations and in the builds it starts, which inherit the variable.
	/// </summary>
	public static class AddInMSBuildSdks
	{
		/// <summary>The environment variable: the add-ins' <c>Sdks</c> folders, separated by <see cref="Path.PathSeparator"/>.</summary>
		public const string VariableName = "OPENDEVELOP_ADDIN_SDKS";

		/// <summary>The <c>Sdks</c> folders of the enabled add-ins, in load order.</summary>
		public static IReadOnlyList<string> FindRoots(IEnumerable<AddIn> addIns)
			=> addIns
				.Where(addIn => addIn.Enabled && !string.IsNullOrEmpty(addIn.FileName))
				.Select(addIn => Path.Combine(Path.GetDirectoryName(addIn.FileName), "Sdks"))
				.Where(Directory.Exists)
				.Distinct(StringComparer.Ordinal)
				.ToList();

		/// <summary>
		/// A folder for <c>MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET</c> of the builds the IDE starts, holding only OpenDevelop's
		/// own resolver: the IDE's <c>SdkResolvers</c> folder also has a NuGet resolver built for this process's architecture,
		/// which a build of another architecture cannot load. Null when there are no add-in SDKs or no resolver.
		/// </summary>
		public static string ChildResolversFolder { get; private set; }

		/// <summary>Sets <see cref="VariableName"/> for this process from the loaded add-ins; called once they are loaded.</summary>
		public static void Publish(IEnumerable<AddIn> addIns)
		{
			var roots = FindRoots(addIns);
			Environment.SetEnvironmentVariable(VariableName, roots.Count == 0 ? null : string.Join(Path.PathSeparator, roots));
			if (roots.Count == 0)
				return;
			LoggingService.Info("MSBuild SDKs from add-ins: " + string.Join(", ", roots));
			string resolver = Path.Combine(AppContext.BaseDirectory, "SdkResolvers", ResolverName, ResolverName + ".dll");
			try {
				ChildResolversFolder = WriteResolverManifest(resolver, Path.Combine(ICSharpCode.SharpDevelop.Util.UserTempFolder.Location, "OpenDevelop-SdkResolvers"));
			} catch (IOException ex) {
				LoggingService.Warn("Builds cannot resolve the add-ins' MSBuild SDKs", ex);
			} catch (UnauthorizedAccessException ex) {
				LoggingService.Warn("Builds cannot resolve the add-ins' MSBuild SDKs", ex);
			}
		}

		internal const string ResolverName = "OpenDevelop.Addin.SdkResolver";

		/// <summary>
		/// Writes, below <paramref name="parent"/>, a resolvers folder whose one manifest names <paramref name="resolverAssembly"/> by its
		/// full path, and returns it; null when the assembly does not exist. One folder per resolver location, so IDEs from
		/// different folders do not overwrite each other's.
		/// </summary>
		public static string WriteResolverManifest(string resolverAssembly, string parent)
		{
			if (!File.Exists(resolverAssembly))
				return null;
			string full = Path.GetFullPath(resolverAssembly);
			string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(full)), 0, 8);
			string folder = Path.Combine(parent, hash);
			string manifestFolder = Path.Combine(folder, ResolverName);
			Directory.CreateDirectory(manifestFolder);
			string manifest = Path.Combine(manifestFolder, ResolverName + ".xml");
			string text = new System.Xml.Linq.XElement("SdkResolver", new System.Xml.Linq.XElement("Path", full)).ToString();
			if (!File.Exists(manifest) || File.ReadAllText(manifest) != text)
				File.WriteAllText(manifest, text);
			return folder;
		}
	}
}
