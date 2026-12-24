using ProGPU.Wpf.Interop;

namespace LibreWPF.Hosting;

/// <summary>The launcher's part of OpenAvalon's file dialogs: the IDE shows its own ones and reaches these through a button.</summary>
partial class LibreWpfFileDialogs
{
	internal static PortableFileDialogResult? ShowSystemPicker(PortableFileDialogRequest request) => Show(request);
}
