// MVP mock/extension: several call sites (TaskListPad.cs) call a (line, column) overload of
// GetInnermostTypeDefinition that existed in the real NRefactory-based build; the abstraction layer only
// exposes the TextLocation-based overload, so this adapts one to the other.
namespace ICSharpCode.TypeSystem
{
	public static class UnresolvedFileLineColumnExtensions
	{
		public static IUnresolvedTypeDefinition GetInnermostTypeDefinition(this IUnresolvedFile file, int line, int column)
		{
			if (file == null)
				return null;
			return file.GetInnermostTypeDefinition(new TextLocation(line, column));
		}
	}
}
