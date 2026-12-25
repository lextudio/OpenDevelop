using Mono.Cecil.Cil;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

static class Instructions
{
	/// <summary>Inserts before an instruction, which stays the target of jumps and the edge of try blocks: it becomes the first of the added ones, and what
	/// it did comes after them.</summary>
	public static void InsertInPlaceOf(this ILProcessor il, Instruction instruction, List<Instruction> added)
	{
		Instruction moved = Instruction.Create(OpCodes.Nop);
		(moved.OpCode, moved.Operand) = (instruction.OpCode, instruction.Operand);
		Instruction last = instruction;
		foreach (Instruction next in added.Skip(1).Append(moved)) {
			il.InsertAfter(last, next);
			last = next;
		}
		(instruction.OpCode, instruction.Operand) = (added[0].OpCode, added[0].Operand);
	}
}
