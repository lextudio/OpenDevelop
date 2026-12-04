using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Chat;

internal static class ChatSettings
{
	const string ProviderKey = "Chat.Provider";
	const string AllProjectsKey = "Chat.AllProjects";
	const string LastProjectFolderKey = "Chat.LastProjectFolder";

	public static string Provider {
		get => SD.PropertyService.Get(ProviderKey, "opencode");
		set => SD.PropertyService.Set(ProviderKey, value ?? string.Empty);
	}

	public static bool AllProjects {
		get => SD.PropertyService.Get(AllProjectsKey, false);
		set => SD.PropertyService.Set(AllProjectsKey, value);
	}

	public static string LastProjectFolder {
		get => SD.PropertyService.Get(LastProjectFolderKey, string.Empty);
		set => SD.PropertyService.Set(LastProjectFolderKey, value ?? string.Empty);
	}
}
