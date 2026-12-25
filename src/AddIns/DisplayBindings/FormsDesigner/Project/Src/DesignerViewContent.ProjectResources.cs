// Copyright (c) 2026 OpenDevelop contributors
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using ICSharpCode.Core;
using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Project;

using OpenDevelop.Extensibility;

namespace ICSharpCode.FormsDesigner
{
	/// <summary>The project's own resources and settings (<c>Properties.Resources</c>): their values for the design host, and an image
	/// of them as the value of a property.</summary>
	public partial class FormsDesignerViewContent
	{
		/// <summary>What the generated files said when they were read last, or null for a file without resources.</summary>
		readonly Dictionary<string, (DateTime Written, ProjectResourceClass Class)> projectResourceClasses = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>The project's .resx and .settings files that have a generated class, other than those of forms.</summary>
		List<ProjectResourceClass> ProjectResourceClasses(IProject project)
		{
			var result = new List<ProjectResourceClass>();
			if (project == null) return result;
			var extension = Path.GetExtension(DesignerCodeFile.FileName.ToString());
			var files = project.Items.OfType<FileProjectItem>().Select(item => item.FileName.ToString());
			// The SDK takes the .resx files in by itself, so the project need not name these.
			foreach (var folder in new[] { "", "Properties", "My Project" }) {
				var path = Path.Combine(project.Directory.ToString(), folder);
				if (Directory.Exists(path)) files = files.Concat(Directory.EnumerateFiles(path));
			}
			foreach (var file in files.Where(file => Path.GetExtension(file).ToLowerInvariant() is ".resx" or ".settings").Distinct(StringComparer.OrdinalIgnoreCase)) {
				var generated = Path.ChangeExtension(file, ".Designer" + extension);
				if (!File.Exists(generated) || FileUtility.IsEqualFileName(generated, DesignerCodeFile.FileName)) continue;
				var written = File.GetLastWriteTimeUtc(generated);
				if (!projectResourceClasses.TryGetValue(generated, out var known) || known.Written != written) {
					try {
						known = (written, ProjectResourceClass.Read(file, File.ReadAllText(generated), extension.Equals(".vb", StringComparison.OrdinalIgnoreCase)));
					} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
						AddInLog.Log.Warn("Forms designer: cannot read " + generated + ": " + exception.Message);
						continue;
					}
					projectResourceClasses[generated] = known;
				}
				if (known.Class != null) result.Add(known.Class);
			}
			return result;
		}

		void AddProjectResourceValues(DesignerDocumentSnapshot snapshot, IProject project)
		{
			var code = snapshot.Files.FirstOrDefault(file => file.Kind == "Designer")?.Text;
			if (code == null || !code.Contains("Resources.", StringComparison.OrdinalIgnoreCase) && !code.Contains(".Default.", StringComparison.OrdinalIgnoreCase)) return;
			foreach (var (fileName, resx) in ProjectResourceValues.Collect(code, snapshot.Language == "VisualBasic", ProjectResourceClasses(project), File.ReadAllBytes))
				snapshot.Files.Add(new DesignerSourceFileSnapshot { FileName = fileName, Kind = "ProjectResource", Base64 = Convert.ToBase64String(resx) });
		}

		/// <summary>The images, or the icons, of the project's resources, for the picker in the Properties pad.</summary>
		internal IReadOnlyList<ProjectImage> ProjectImages(string propertyTypeName)
		{
			var project = GetProjectForFile();
			return ProjectResourceClasses(project).Where(type => !type.IsSettings)
				.SelectMany(type => ProjectResourceValues.Images(type, propertyTypeName, project.RootNamespace, File.ReadAllBytes)).ToList();
		}

		/// <summary>Lets the property read a resource of the project, or, with an empty expression, takes its image away. An image that the form
		/// had for it in its own .resx goes too.</summary>
		internal System.Threading.Tasks.Task SetRemoteProjectImageAsync(string componentName, string propertyName, string expression)
			=> ReplaceRemoteDocumentsAsync(target => {
				var property = CurrentRemoteProperty(componentName, propertyName);
				SetImageAssignment(target, componentName, property, expression);
				if (OwnResource(property) is { } resource)
					target.ResourceBytes[resource] = ResxImageResourceEditor.RemoveValue(target.ResourceBytes[resource], property.ResourceKey);
			});

		/// <summary>The form's own .resx file that has the value of the property, or null when it is a resource of the project.</summary>
		string OwnResource(DesignerPropertyInfo property) => String.IsNullOrEmpty(property.ResourceFileName) ? null
			: Files.Where(file => !sourceCodeStorage.ContainsFile(file)).Select(file => file.FileName.ToString())
				.FirstOrDefault(file => String.Equals(file, property.ResourceFileName, StringComparison.OrdinalIgnoreCase));

		void SetImageAssignment(RemoteDocumentSet target, string componentName, DesignerPropertyInfo property, string expression)
		{
			var sourceName = DesignerCodeFile.FileName.ToString();
			var rootName = RemoteDesignerState?.Components.FirstOrDefault(component => String.IsNullOrEmpty(component.Parent)
				&& component.IsControl && !component.IsTrayComponent)?.Name;
			target.SourceTexts[sourceName] = ResourceImageSourceBinding.SetAssignment(target.SourceTexts[sourceName],
				sourceName.EndsWith(".vb", StringComparison.OrdinalIgnoreCase), componentName == rootName ? "" : componentName, property.Name, expression);
		}
	}
}
