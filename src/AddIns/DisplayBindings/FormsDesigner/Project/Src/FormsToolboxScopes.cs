// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Collections.Generic;
using System.Drawing.Design;
using System.IO;
using System.Linq;

using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.FormsDesigner
{
	/// <summary>The Toolbox has the controls of all projects whose forms were opened, in one scope for each assembly. This tells which of them a
	/// form can use.</summary>
	static class FormsToolboxScopes
	{
		internal static string Of(string assemblyName) => "winforms:" + assemblyName.ToLowerInvariant();

		/// <summary>The scopes of the controls that a form of <paramref name="project"/> can use: those of the project, of what it refers to and,
		/// as in Visual Studio, of the projects beside it that it could refer to.</summary>
		internal static string[] For(IProject project)
		{
			if (project is not MSBuildBasedProject own) return [];
			var others = Others(project).ToList();
			// The output folder can still have the assembly of a project that is not referred to any more.
			return OutputFiles(project).Select(Path.GetFileNameWithoutExtension)
				.Except(others.Select(other => other.AssemblyName), StringComparer.OrdinalIgnoreCase)
				.Append(own.AssemblyName)
				.Concat(others.Where(other => HasControls(other) && (IsReferredTo(project, other) || ProjectReferences.CanAdd(project, other))).Select(other => other.AssemblyName))
				.Select(Of).Distinct().ToArray();
		}

		/// <summary>The project beside <paramref name="project"/> that has the control and that it must refer to before a form can have one; null if it has all it needs.</summary>
		internal static IProject MissingReference(IProject project, string typeName)
		{
			if (project == null) return null;
			var missing = Others(project).Where(other => HasControls(other) && !IsReferredTo(project, other)).ToList();
			// The project may have a control of the same name itself.
			if (For(project).Except(missing.Select(other => Of(other.AssemblyName))).Any(HasIt)) return null;
			return missing.FirstOrDefault(other => HasIt(Of(other.AssemblyName)) && ProjectReferences.CanAdd(project, other));

			bool HasIt(string scope) => SharedToolbox.Instance.Items(scope).Any(item => item.Payload is ToolboxItem tool && tool.TypeName == typeName);
		}

		/// <summary>What the projects that <paramref name="project"/> refers to have built and its next build will copy into its output folder, which has
		/// the files <paramref name="present"/> now.</summary>
		internal static IEnumerable<string> FilesToCome(IProject project, IEnumerable<string> present)
		{
			var names = present.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
			return project == null ? [] : Others(project).Where(other => ProjectReferences.Refers(project, other)).SelectMany(OutputFiles)
				.Where(file => names.Add(Path.GetFileName(file))).ToList();
		}

		static IEnumerable<MSBuildBasedProject> Others(IProject project)
			=> project.ParentSolution.Projects.OfType<MSBuildBasedProject>().Where(other => other != project && !String.IsNullOrEmpty(other.AssemblyName));

		static bool HasControls(MSBuildBasedProject project) => SharedToolbox.Instance.Items(Of(project.AssemblyName)).Any();

		// The assembly can be referred to as a file, too.
		static bool IsReferredTo(IProject project, MSBuildBasedProject other)
			=> ProjectReferences.Refers(project, other) || project.GetItemsOfType(ItemType.Reference)
				.Any(reference => reference.Include.Split(',')[0].Trim().Equals(other.AssemblyName, StringComparison.OrdinalIgnoreCase));

		static string[] OutputFiles(IProject project)
			=> Path.GetDirectoryName(project.OutputAssemblyFullPath?.ToString()) is { Length: > 0 } folder && Directory.Exists(folder) ? Directory.GetFiles(folder, "*.dll") : [];
	}
}
