using System.Windows.Forms;
using Microsoft.CodeAnalysis;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// SuspendLayout and ResumeLayout of the code, as the running program has them. Without them each line lays out the form anew, and what is
/// anchored moves when the Padding or the size of its container is set after it was added.
/// </summary>
sealed partial class SnapshotDesignerLoader
{
	readonly List<Control> suspended = [];
	readonly List<Control> laidOutAtTheEnd = [];

	/// <summary>Whether the statement was such a call. PerformLayout comes for all of them at the end.</summary>
	bool ExecuteLayoutCall(SyntaxNode statement)
	{
		var target = DesignerHostService.NormalizeTarget(DesignerHostService.TargetOf(statement));
		var name = target[(target.LastIndexOf('.') + 1)..];
		if (name is not ("SuspendLayout" or "ResumeLayout")) return false;
		if ((target == name ? components["this"] : ResolveObject(target[..^(name.Length + 1)])) is not Control control) return true;
		if (name == "SuspendLayout") {
			control.SuspendLayout();
			suspended.Add(control);
			if (!laidOutAtTheEnd.Contains(control)) laidOutAtTheEnd.Add(control);
		} else if (suspended.Remove(control))
			Resume(control);
		return true;
	}

	void Resume(Control control)
	{
		// Here the form would be scaled for the fonts of this system. DesignerHostService does it, for those of Windows.
		if (components["this"] is ContainerControl form) form.AutoScaleDimensions = form.CurrentAutoScaleDimensions;
		control.ResumeLayout(false);
	}

	void FinishLayout()
	{
		// Code that somebody has written may lack a call.
		foreach (var control in suspended.AsEnumerable().Reverse().ToList()) Resume(control);
		suspended.Clear();
		foreach (var control in laidOutAtTheEnd) control.PerformLayout();
	}
}
