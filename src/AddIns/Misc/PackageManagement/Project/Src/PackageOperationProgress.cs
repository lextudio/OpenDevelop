// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;

namespace ICSharpCode.PackageManagement
{
	public enum PackageChange
	{
		Install,
		Update,
		Remove
	}

	/// <summary>What a package operation does at the moment.</summary>
	/// <param name="Text">What it does, with its number when there are several changes.</param>
	/// <param name="Number">The number of the change, from 1; 0 for the restore, whose length nobody knows.</param>
	/// <param name="Count">How many changes the operation makes. The restore comes after them.</param>
	/// <param name="Started">When the restore began (<see cref="Environment.TickCount64"/>).</param>
	/// <param name="Output">The last line that the restore wrote.</param>
	/// <param name="Fetched">How many packages the restore has brought into the packages folder.</param>
	/// <param name="Package">The last of them; empty when <paramref name="Output"/> is newer.</param>
	public sealed record PackageOperationStep(string Text, int Number, int Count, long Started = 0, string Output = "", int Fetched = 0, string Package = "")
	{
		public bool IsRestore => Number == 0;

		/// <summary>The text with what changes while the step runs: the seconds, and the last package or line of a restore.</summary>
		public string Describe(long now)
		{
			if (!IsRestore)
				return Text;
			long seconds = Math.Max(0, now - Started) / 1000;
			if (Package.Length > 0)
				return PackageManagementText.Format("Progress.RestoringPackage", "Restoring packages... {0} s: {1} (packages fetched: {2})", seconds, Package, Fetched);
			return Output.Length == 0
				? PackageManagementText.Format("Progress.RestoringSeconds", "Restoring packages... {0} s", seconds)
				: PackageManagementText.Format("Progress.RestoringOutput", "Restoring packages... {0} s: {1}", seconds, Output);
		}
	}

	/// <summary>
	/// What the operation of <see cref="PackageOperationGate"/> does and how far it is, for the status line of the dialog. The
	/// code that does the work reports it from the thread of the operation; the same code outside of an operation reports nothing.
	/// </summary>
	public static class PackageOperationProgress
	{
		sealed class Operation
		{
			public int Count, Number;
			public string Result = string.Empty;
			public CancellationToken Cancellation;
			public readonly HashSet<string> Packages = new(StringComparer.OrdinalIgnoreCase);
			public readonly HashSet<string> Projects = new(StringComparer.OrdinalIgnoreCase);
		}

		// An operation runs on one thread, and only its own reports belong to it.
		[ThreadStatic]
		static Operation? current;
		static volatile PackageOperationStep? step;
		static volatile string result = string.Empty;
		static int posted;

		/// <summary>Raised on the UI thread after <see cref="Step"/> changed; once for several quick changes.</summary>
		public static event EventHandler? Changed;

		/// <summary>Null until the operation reports something.</summary>
		public static PackageOperationStep? Step => step;

		/// <summary>What the last operation did, also when it was cancelled; empty when it failed or changed nothing, and while one runs.</summary>
		public static string Result => result;

		internal static void Reset()
		{
			step = null;
			result = string.Empty;
		}

		/// <summary>Runs the work of an operation on this thread.</summary>
		internal static void Run(Action work, CancellationToken cancellation)
		{
			var operation = current = new Operation { Cancellation = cancellation };
			try {
				work();
				result = operation.Number > 1
					? PackageManagementText.Format("Progress.Done", "Done. Packages changed: {0}. Projects changed: {1}.", operation.Packages.Count, operation.Projects.Count)
					: operation.Result;
			} catch (OperationCanceledException ex) when (cancellation.IsCancellationRequested) {
				result = ex.Message;
				throw;
			} finally {
				current = null;
			}
		}

		/// <summary>Is cancelled when the user cancels the operation of this thread; never outside of one.</summary>
		internal static CancellationToken Cancellation => current?.Cancellation ?? CancellationToken.None;

		/// <summary>Says how many changes will come. The first to say so knows all of them.</summary>
		public static void Expect(int changes)
		{
			if (current is { Count: 0 } operation)
				operation.Count = changes;
		}

		/// <summary>The next change begins.</summary>
		public static void Change(PackageChange change, string package, string? version, string project)
		{
			if (current is not { } operation)
				return;
			operation.Number++;
			operation.Count = Math.Max(operation.Count, operation.Number);
			operation.Packages.Add(package);
			operation.Projects.Add(project);
			string text;
			switch (change) {
				case PackageChange.Install:
					text = PackageManagementText.Format("Progress.Installing", "Installing {0} {1} in {2}", package, version ?? "", project);
					operation.Result = PackageManagementText.Format("Progress.Installed", "Installed {0} {1} in {2}", package, version ?? "", project);
					break;
				case PackageChange.Update:
					text = PackageManagementText.Format("Progress.Updating", "Updating {0} to {1} in {2}", package, version ?? "", project);
					operation.Result = PackageManagementText.Format("Progress.Updated", "Updated {0} to {1} in {2}", package, version ?? "", project);
					break;
				default:
					text = PackageManagementText.Format("Progress.Removing", "Removing {0} from {1}", package, project);
					operation.Result = PackageManagementText.Format("Progress.Removed", "Removed {0} from {1}", package, project);
					break;
			}
			if (operation.Count > 1)
				text = PackageManagementText.Format("Progress.Numbered", "{0} ({1} of {2})", text, operation.Number, operation.Count);
			Publish(new PackageOperationStep(text, operation.Number, operation.Count));
		}

		/// <summary>A restore begins. Several in a row, one for each project, are one step.</summary>
		public static void Restoring()
		{
			if (current is { } operation && step is not { IsRestore: true })
				Publish(new PackageOperationStep(PackageManagementText.Get("Progress.Restoring", "Restoring packages..."), 0, operation.Count, Environment.TickCount64));
		}

		/// <summary>The restore wrote a line.</summary>
		public static void RestoreOutput(string line)
		{
			if (current != null)
				UpdateRestore(restore => restore with { Output = line, Package = "" });
		}

		/// <summary>
		/// For the restore of this thread's operation: takes each package that it brings into the packages folder, from any thread. Null outside of
		/// an operation, and where the IDE has no thread to spare for it (browser) or it is not known to work (iPad).
		/// </summary>
		public static Action<string>? PackageFetched => current == null || OperatingSystem.IsBrowser() || OperatingSystem.IsIOS()
			? null
			: package => UpdateRestore(restore => restore with { Package = package, Fetched = restore.Fetched + 1 });

		static readonly object restoreLock = new();

		static void UpdateRestore(Func<PackageOperationStep, PackageOperationStep> update)
		{
			lock (restoreLock) {
				if (step is { IsRestore: true } restore)
					step = update(restore);
				else
					return;
			}
			Announce();
		}

		static void Publish(PackageOperationStep newStep)
		{
			step = newStep;
			Announce();
		}

		static void Announce()
		{
			if (Interlocked.Exchange(ref posted, 1) != 0)
				return;
			UiThread.Post(() => {
				Volatile.Write(ref posted, 0);
				Changed?.Invoke(null, EventArgs.Empty);
			});
		}
	}
}
