using System;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// The project properties that decide <see cref="IProject.IsStartable"/> (DotNetStartBehavior): what the start action is,
	/// the external program or URL it names, and the output type. The solution watches them so the startup project, the
	/// project tree and the launch target menu follow a change made in the project options.
	/// </summary>
	public static class StartabilityProperties
	{
		public static bool Affects(string propertyName)
		{
			return string.Equals(propertyName, "StartAction", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(propertyName, "StartProgram", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(propertyName, "StartURL", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(propertyName, "OutputType", StringComparison.OrdinalIgnoreCase);
		}
	}
}
