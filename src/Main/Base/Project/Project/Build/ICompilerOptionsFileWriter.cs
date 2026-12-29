// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Optionally implemented by an <see cref="IMSBuildEngine"/>: writes the file with which a build hands the options of
	/// source generators to the compiler (obj/…/App.GeneratedMSBuildEditorConfig.editorconfig), without compiling.
	/// </summary>
	public interface ICompilerOptionsFileWriter
	{
		/// <summary>Never throws: without the file the generators that need it write nothing, as before the first build.</summary>
		void WriteCompilerOptionsFile(MSBuildBasedProject project, string targetFramework);
	}
}
