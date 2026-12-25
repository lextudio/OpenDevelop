using System.Reflection;
using System.Runtime.CompilerServices;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>A thread that runs the program's own code.</summary>
sealed class ProgramThread
{
	public Thread Thread { get; } = Thread.CurrentThread;
	public ProgramFrame? Top { get; set; }
	/// <summary>The thread works for the debugger, which does not stop itself.</summary>
	public bool IsBusy { get; set; }

	public int Id => Thread.ManagedThreadId;

	public IEnumerable<ProgramFrame> Frames {
		get {
			for (ProgramFrame? frame = Top; frame != null; frame = frame.Parent) {
				if (!frame.HasLeft)
					yield return frame;
			}
		}
	}

	/// <summary>Runs code of the program for the debugger: it does not stop, and leaves no trace on the stack.</summary>
	public void RunQuietly(Action action)
	{
		(ProgramFrame? top, bool wasBusy) = (Top, IsBusy);
		IsBusy = true;
		try {
			action();
		} finally {
			(Top, IsBusy) = (top, wasBusy);
		}
	}
}

/// <summary>One call of a method of the program.</summary>
public sealed class ProgramFrame
{
	internal ProgramFrame(ProgramThread thread, WovenMethod method) => (Thread, Method) = (thread, method);

	internal ProgramFrame? Parent { get; init; }
	internal ProgramThread Thread { get; }
	internal WovenMethod Method { get; }
	/// <summary>The number of the statement where the method is.</summary>
	internal int StatementId { get; set; }
	internal int Depth { get; init; }
	/// <summary>The address of the addresses of `this`, the parameters and the variables.</summary>
	internal nint Slots { get; init; }
	/// <summary>Where it is on the stack.</summary>
	internal nint Address { get; init; }
	internal RuntimeMethodHandle Handle { get; init; }
	internal RuntimeTypeHandle Type { get; init; }
	internal bool HasLeft { get; set; }

	internal Statement Statement => Weaver.Statements[StatementId];
	internal MethodBase MethodBase => field ??= MethodBase.GetMethodFromHandle(Handle, Type)!;
	/// <summary>The object of an asynchronous method that goes on after an await, maybe on another thread; else null.</summary>
	internal object? AsyncMachine => Method.IsAsynchronous ? FrameVariables.GetThis(this) : null;
}

/// <summary>Called by the woven program.</summary>
public static class Hook
{
	static readonly List<ProgramThread> threads = [];
	/// <summary>Where an asynchronous method or iterator left. It goes on there without passing a statement.</summary>
	static readonly ConditionalWeakTable<object, StrongBox<int>> leftAt = [];
	[ThreadStatic]
	static ProgramThread? current;

	/// <summary>The stack of .NET's interpreter grows upwards, the one of compiled code downwards.</summary>
	static readonly bool growsUpwards = IsBelow(0);

	/// <summary>By the number of the statement: it has a breakpoint.</summary>
	internal static bool[] Stops = [];
	/// <summary>Every statement matters: a step or pause waits for one, or another thread has stopped.</summary>
	internal static volatile bool WatchesEveryStatement;

	internal static ProgramThread CurrentThread {
		get {
			if (current == null) {
				lock (threads) {
					threads.RemoveAll(thread => !thread.Thread.IsAlive);
					threads.Add(current = new ProgramThread());
				}
			}
			return current;
		}
	}

	internal static ProgramThread[] Threads {
		get {
			lock (threads)
				return [.. threads.Where(thread => thread.Thread.IsAlive)];
		}
	}

	public static ProgramFrame Enter(int methodId, nint slots, nint address, RuntimeMethodHandle handle, RuntimeTypeHandle type)
	{
		ProgramThread thread = CurrentThread;
		ProgramFrame? parent = thread.Top;
		// Frames at or above this one have ended with an exception.
		while (parent != null && (parent.HasLeft || parent.Address == address || parent.Address > address == growsUpwards))
			parent = parent.Parent;
		WovenMethod method = Weaver.Methods[methodId];
		return thread.Top = new ProgramFrame(thread, method) {
			Parent = parent,
			StatementId = method.Resumes && leftAt.TryGetValue(GetMachine(slots), out StrongBox<int>? left) ? left.Value : method.FirstStatement,
			Slots = slots,
			Address = address,
			Handle = handle,
			Type = type,
			Depth = (parent?.Depth ?? 0) + 1,
		};
	}

	public static void At(ProgramFrame frame, int statementId)
	{
		frame.StatementId = statementId;
		frame.Thread.Top = frame;
		if (WatchesEveryStatement || Stops[statementId])
			Execution.Check(frame);
	}

	public static void Leave(ProgramFrame frame)
	{
		if (frame.Method.Resumes)
			leftAt.GetOrCreateValue(GetMachine(frame.Slots)).Value = frame.StatementId;
		frame.HasLeft = true;
		frame.Thread.Top = frame.Parent;
	}

	/// <summary>In place of Debugger.Break.</summary>
	public static void Break() => Execution.Break(CurrentThread);

	/// <summary>In place of Debugger.IsAttached.</summary>
	public static bool IsAttached() => true;

	/// <summary>Whether the caller's variables, or in the first call its own caller's, are at lower addresses.</summary>
	[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
	static unsafe bool IsBelow(nint caller)
	{
		int here = 0;
		return caller == 0 ? IsBelow((nint)(&here)) : caller < (nint)(&here);
	}

	/// <summary>`this`, the first of the slots.</summary>
	static unsafe object GetMachine(nint slots) => Unsafe.Read<object>((void*)*(nint*)slots);
}
