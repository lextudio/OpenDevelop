using Mono.Cecil;
using OpenDevelop.Launchers.iPad.Programs;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

static partial class Weaver
{
	/// <summary>A program that is debugged asks at each statement whether it has ended, see <see cref="Execution.Check"/>.</summary>
	static partial void Prepare(ModuleDefinition module) => ProgramWeaver.Replace(module);
}
