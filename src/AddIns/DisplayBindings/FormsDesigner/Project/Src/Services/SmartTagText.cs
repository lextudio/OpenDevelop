#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>What the tag at a selected control shows of the tasks and the verbs of its designer.</summary>
	static class SmartTagText
	{
		/// <summary>Without the "&amp;" of an access key; two of them are one that is meant.</summary>
		internal static string Shown(string? text) => String.Join("&", (text ?? "").Split("&&").Select(part => part.Replace("&", "")));

		/// <summary>Which editor of the Properties pad a task of the kind "Editor" opens: "Items", "Images", "Image" or "Mask", or "" for none.
		/// The host gives a list that it cannot write no editor.</summary>
		internal static string EditorOf(DesignerPropertyInfo? property) => property switch {
			{ EditorKind: "ItemsCollection" } => "Items",
			{ EditorKind: "ImageListImages" } => "Images",
			{ TypeName: "System.Drawing.Image" or "System.Drawing.Bitmap" or "System.Drawing.Icon" } => "Image",
			{ Name: "Mask", IsReadOnly: false } => "Mask",
			_ => ""
		};

		/// <summary>The verbs that are not among the tasks: some designers, such as that of a TableLayoutPanel, give both lists the same entries.</summary>
		internal static List<DesignerVerbInfo> WithoutTasks(IEnumerable<DesignerVerbInfo> verbs, DesignerSmartTagActions actions)
		{
			var tasks = (actions.Accepted ? actions.Items : []).Where(item => item.Kind == "Method").Select(item => Shown(item.DisplayName)).ToHashSet(StringComparer.Ordinal);
			return verbs.Where(verb => !tasks.Contains(Shown(verb.Text))).ToList();
		}
	}
}
