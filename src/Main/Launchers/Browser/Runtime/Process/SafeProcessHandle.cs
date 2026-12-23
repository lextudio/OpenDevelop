namespace Microsoft.Win32.SafeHandles;

/// <summary>Named by signatures only.</summary>
public sealed class SafeProcessHandle : SafeHandleZeroOrMinusOneIsInvalid
{
	public SafeProcessHandle() : base(true) { }
	public SafeProcessHandle(System.IntPtr existingHandle, bool ownsHandle) : base(ownsHandle) => SetHandle(existingHandle);
	protected override bool ReleaseHandle() => true;
}
