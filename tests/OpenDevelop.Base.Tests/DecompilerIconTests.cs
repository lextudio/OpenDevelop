using System.Reflection;
using System.Windows.Media;
using ICSharpCode.ILSpy;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The icons of the decompiler's types and members: ILSpy's own, with its overlays for the access, static and extension.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class DecompilerIconTests
{
	[UIFact]
	public void EveryAccessButPublic_HasItsOwnOverlay()
	{
		Assert.Same(Images.Method, Images.GetIcon(MemberIcon.Method, AccessOverlayIcon.Public, false, false));

		var overlays = Enum.GetValues<AccessOverlayIcon>().Where(access => access != AccessOverlayIcon.Public)
			.Select(access => Assert.Single(Parts(Images.GetIcon(MemberIcon.Method, access, false, false)).Skip(1))).ToList();
		overlays.Add(Assert.Single(Parts(Images.GetIcon(MemberIcon.Method, AccessOverlayIcon.Public, true, false)).Skip(1)));
		overlays.Add(Assert.Single(Parts(Images.GetIcon(MemberIcon.Method, AccessOverlayIcon.Public, false, true)).Skip(1)));

		Assert.Equal(8, overlays.Distinct().Count());
		Assert.DoesNotContain(Images.Class, overlays); // the picture for a missing one
		// Drawn over the whole icon: smaller, an overlay would cover the member.
		Assert.All(overlays, overlay => Assert.Equal((16.0, 16.0), (Math.Round(overlay.Width, 2), Math.Round(overlay.Height, 2))));

		Assert.Equal(3, Parts(Images.GetIcon(TypeIcon.Class, AccessOverlayIcon.Internal, true)).Count);
	}

	[UIFact]
	public void MembersOfSourceFiles_HaveTheSameIcons()
	{
		var icons = new ICSharpCode.ILSpyAddIn.DecompilerNodeProvider();
		ImageSource Icon(SourceMemberKind kind, SourceMemberAccess access, bool isStatic = false) => icons.GetIcon(new SourceMember("A", kind, access, isStatic, false, 1, 1, []));
		foreach (var kind in Enum.GetValues<SourceMemberKind>())
			foreach (var access in Enum.GetValues<SourceMemberAccess>())
				Assert.NotNull(Icon(kind, access));
		Assert.Same(Images.GetIcon(TypeIcon.Class, AccessOverlayIcon.Internal, true), Icon(SourceMemberKind.Class, SourceMemberAccess.Internal, true));
		Assert.Same(Images.GetIcon(MemberIcon.Method, AccessOverlayIcon.Private, false, false), Icon(SourceMemberKind.Method, SourceMemberAccess.Private));
	}

	[UIFact]
	public void EveryIcon_IsIlSpysOwn()
	{
		// The class is also the picture for a missing one; the code view shows it on purpose.
		var classes = typeof(Images).GetFields(BindingFlags.Public | BindingFlags.Static)
			.Where(field => ReferenceEquals(field.GetValue(null), Images.Class)).Select(field => field.Name).Order();
		Assert.Equal(["Class", "ViewCode"], classes);

		Assert.NotSame(Images.Method, Images.Constructor);
		Assert.NotSame(Images.Method, Images.VirtualMethod);
		Assert.NotSame(Images.Field, Images.FieldReadOnly);
	}

	/// <summary>The pictures an icon is composed of: the member first.</summary>
	static List<ImageSource> Parts(ImageSource icon)
	{
		var parts = new List<ImageSource>();
		Collect(((DrawingImage)icon).Drawing, parts);
		return parts;
	}

	static void Collect(Drawing drawing, List<ImageSource> parts)
	{
		if (drawing is ImageDrawing image)
			parts.Add(image.ImageSource);
		else if (drawing is DrawingGroup group)
			foreach (var child in group.Children)
				Collect(child, parts);
	}
}
