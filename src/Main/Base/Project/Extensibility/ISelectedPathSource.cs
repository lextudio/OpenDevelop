namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Implemented by a menu caller that stands for a file or folder (a Solution Explorer node), so an
	/// OpenDevelop.Extensibility command's <c>IClientContext.GetSelectedPathAsync</c> returns its path.
	/// </summary>
	public interface ISelectedPathSource
	{
		/// <summary>The full path of the item.</summary>
		string SelectedPath { get; }
	}
}
