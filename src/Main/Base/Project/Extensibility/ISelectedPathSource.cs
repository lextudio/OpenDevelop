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

	/// <summary>
	/// Implemented by the caller of a menu that is shown for several files or folders at once. It has no single path, so that a
	/// command cannot take one of them for the whole selection.
	/// </summary>
	public interface ISelectedPathsSource
	{
		/// <summary>The full paths of the items, in the order they are shown.</summary>
		System.Collections.Generic.IReadOnlyList<string> SelectedPaths { get; }
	}
}
