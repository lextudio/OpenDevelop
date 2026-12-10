using OpenDevelop.Extensibility;

namespace OpenDevelopExtension._1;

/// <summary>Describes the extension to OpenDevelop. The build writes its .addin manifest from this class.</summary>
[Contribution]
public sealed class ExtensionEntryPoint : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new("OpenDevelopExtension._1", new Version(1, 0), "Your name", "OpenDevelopExtension.1"),
	};
}
