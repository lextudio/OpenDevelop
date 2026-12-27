// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Designer.Shell;

/// <summary>An object of the Properties pad whose designer can take the edits of several selected objects as one.</summary>
public interface IGroupedEdits
{
	/// <summary>All edits until the result is disposed are one undo step. Null when the designer has none.</summary>
	IDisposable? BeginGroup();
}

/// <summary>
/// Makes one edit of those that are asked for while a group is open. A value typed for several selected controls is then one undo
/// step and one answer, for which the Properties pad builds its rows once. What one control refuses, the others still take.
/// </summary>
/// <param name="run">Runs one edit of the document, as one undo step.</param>
public sealed class EditGroup<TState>(Func<Func<Task<TState>>, Task<TState>> run)
{
	List<Member>? members;

	/// <summary>Whether the next edit becomes a part of a group.</summary>
	public bool IsOpen => members != null;

	/// <summary>Runs the edit, or keeps it until the open group ends. The task is that of this edit alone.</summary>
	public Task<TState> Run(Func<Task<TState>> edit)
	{
		if (members == null) return run(edit);
		var member = new Member(edit);
		members.Add(member);
		return member.Answer.Task;
	}

	/// <summary>Opens a group, which ends with the disposal of the result. A group in an open one is a part of it.</summary>
	public IDisposable Begin()
	{
		if (members != null) return new End(null);
		members = new();
		return new End(this);
	}

	void Close()
	{
		var group = members!;
		members = null;
		if (group.Count > 0) _ = RunAsync(group);
	}

	async Task RunAsync(List<Member> group)
	{
		try {
			var state = await run(async () => {
				var accepted = false;
				TState last = default!;
				foreach (var member in group)
					try {
						last = await member.Edit();
						accepted = true;
					} catch (Exception exception) {
						member.Error = exception;
					}
				return accepted ? last : throw group[0].Error!;
			});
			foreach (var member in group)
				if (member.Error == null) member.Answer.TrySetResult(state);
				else member.Answer.TrySetException(member.Error);
		} catch (Exception exception) {
			foreach (var member in group) member.Answer.TrySetException(member.Error ?? exception);
		}
	}

	sealed class Member(Func<Task<TState>> edit)
	{
		public Func<Task<TState>> Edit => edit;
		public Exception? Error;
		public readonly TaskCompletionSource<TState> Answer = new();
	}

	sealed class End(EditGroup<TState>? group) : IDisposable
	{
		EditGroup<TState>? group = group;

		public void Dispose()
		{
			var open = group;
			group = null;
			open?.Close();
		}
	}
}
