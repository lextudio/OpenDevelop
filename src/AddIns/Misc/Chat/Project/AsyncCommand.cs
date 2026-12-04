using System;
using System.Threading.Tasks;
using System.Windows.Input;
using ICSharpCode.Core;

namespace OpenDevelop.Chat.ViewModels;

internal sealed class AsyncCommand : ICommand
{
	readonly Func<Task> execute;
	readonly Func<bool>? canExecute;

	public AsyncCommand(Func<Task> execute, Func<bool>? canExecute = null)
	{
		this.execute = execute ?? throw new ArgumentNullException(nameof(execute));
		this.canExecute = canExecute;
	}

	public event EventHandler? CanExecuteChanged;

	public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

	public async void Execute(object? parameter)
	{
		if (!CanExecute(parameter))
			return;
		try {
			await execute().ConfigureAwait(true);
		} catch (Exception ex) {
			LoggingService.Error("Chat command failed", ex);
		}
	}

	public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

internal sealed class AsyncCommand<T> : ICommand
{
	readonly Func<T, Task> execute;
	readonly Func<T, bool>? canExecute;

	public AsyncCommand(Func<T, Task> execute, Func<T, bool>? canExecute = null)
	{
		this.execute = execute ?? throw new ArgumentNullException(nameof(execute));
		this.canExecute = canExecute;
	}

	public event EventHandler? CanExecuteChanged;

	public bool CanExecute(object? parameter)
		=> parameter is T value && (canExecute?.Invoke(value) ?? true);

	public async void Execute(object? parameter)
	{
		if (parameter is not T value || !CanExecute(parameter))
			return;
		try {
			await execute(value).ConfigureAwait(true);
		} catch (Exception ex) {
			LoggingService.Error("Chat command failed", ex);
		}
	}

	public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
