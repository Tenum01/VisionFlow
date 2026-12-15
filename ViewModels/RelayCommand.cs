using System.Windows.Input;

namespace VisionFlow.ViewModels;

internal sealed class RelayCommand(Action<object?> execute, Predicate<object?>? enabled = null) : ICommand
{
    public bool CanExecute(object? parameter) => enabled?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => execute(parameter);
    public event EventHandler? CanExecuteChanged;
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
