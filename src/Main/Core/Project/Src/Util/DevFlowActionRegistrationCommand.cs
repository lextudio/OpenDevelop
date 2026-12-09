namespace ICSharpCode.Core
{
	/// <summary>
	/// A no-op add-in-tree command used solely to load its containing add-in assembly before
	/// DevFlow discovers action attributes. Keep the concrete command type in each add-in: its
	/// manifest is the compatibility boundary; this base centralizes only the identical behavior.
	/// </summary>
	[System.Obsolete("The AddIn-tree API is replaced by OpenDevelop.Extensibility: a [Contribution] Command with RunAtStartup loads its assembly by existing. See doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public abstract class DevFlowActionRegistrationCommand : AbstractCommand
	{
		public sealed override void Run()
		{
		}
	}
}
