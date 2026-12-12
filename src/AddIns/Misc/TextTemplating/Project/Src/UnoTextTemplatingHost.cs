using System.Collections.Generic;
using System;
using System.IO;
using System.Reflection;
using Mono.TextTemplating;

namespace ICSharpCode.TextTemplating
{
	public class UnoTextTemplatingHost : TemplateGenerator
	{
		protected override string ResolveAssemblyReference(string assemblyReference)
		{
			if (Path.IsPathRooted(assemblyReference))
			{
				if (File.Exists(assemblyReference))
					return assemblyReference;
				return null;
			}

			foreach (var referencePath in ReferencePaths)
			{
				var path = Path.Combine(referencePath, assemblyReference);
				if (File.Exists(path))
					return path;
			}

			var name = assemblyReference.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
				? assemblyReference.Substring(0, assemblyReference.Length - 4)
				: assemblyReference;

			try
			{
				var asm = Assembly.Load(name);
				if (asm is not null && !asm.IsDynamic && !string.IsNullOrEmpty(asm.Location))
					return asm.Location;
			}
			catch { }

			return null;
		}

		/// <summary>Every include loaded so far, by file name, at the path it was read from.</summary>
		public Dictionary<string, string> IncludeLocations { get; } = new(StringComparer.OrdinalIgnoreCase);

		protected override bool LoadIncludeText(string requestFileName, out string content, out string location)
		{
			bool loaded = base.LoadIncludeText(SubstitutePlaceholders(requestFileName), out content, out location);
			if (loaded && !string.IsNullOrEmpty(location))
				IncludeLocations[System.IO.Path.GetFileName(location)] = location;
			return loaded;
		}

		protected override string ResolvePath(string path)
		{
			return base.ResolvePath(SubstitutePlaceholders(path));
		}

		/// <summary>Replaces the placeholders a template's paths may use; none by default.</summary>
		protected virtual string SubstitutePlaceholders(string value)
		{
			return value;
		}
	}
}
