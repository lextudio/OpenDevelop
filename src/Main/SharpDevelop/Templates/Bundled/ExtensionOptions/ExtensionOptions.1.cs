using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace ExtensionNamespace;

/// <summary>
/// The extension's settings. The IDE shows every [Contribution] setting on the extension's page in Tools > Options.
/// A command reads one with <c>await Extensibility.Settings().ReadEffectiveValueAsync(ExtensionOptions__1.Enabled, cancellationToken)</c>.
/// </summary>
public static class ExtensionOptions__1
{
	[Contribution]
	public static Setting<bool> Enabled { get; } = Setting.Boolean("ExtensionOptions__1.enabled", "Enabled", true);

	[Contribution]
	public static Setting<string> Greeting { get; } = Setting.String("ExtensionOptions__1.greeting", "Greeting", "Hello");
}
