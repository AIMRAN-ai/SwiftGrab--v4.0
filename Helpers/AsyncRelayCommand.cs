using System;
using System.Threading.Tasks;
using System.Windows.Input;

namespace SwiftGrab.Helpers
{
    public class AsyncRelayCommand : ICommand
    {
        private readonly Func<object?, Task> _executeAsync;
        private readonly Func<object?, bool>? _canExecute;
        private bool _isExecuting;

        public AsyncRelayCommand(Func<object?, Task> executeAsync, Func<object?, bool>? canExecute = null)
        {
            _executeAsync = executeAsync ?? throw new ArgumentNullException(nameof(executeAsync));
            _canExecute = canExecute;
        }

        public bool CanExecute(object? parameter)
        {
            return !_isExecuting && (_canExecute?.Invoke(parameter) ?? true);
        }

        public async void Execute(object? parameter)
        {
            if (!CanExecute(parameter))
                return;

            try
            {
                _isExecuting = true;
                RaiseCanExecuteChanged();
                await _executeAsync(parameter);
            }
            catch (Exception ex)
            {
                // Prevent unhandled exceptions in async void from crashing the process.
                // Route through the WPF dispatcher's unhandled exception handler.
                System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                    () => throw new InvalidOperationException(
                        $"Async command failed: {ex.Message}", ex));
            }
            finally
            {
                _isExecuting = false;
                RaiseCanExecuteChanged();
            }
        }

        // Hook WPF's central command manager (same as RelayCommand) so CanExecute is
        // re-queried automatically on UI interaction — otherwise a command whose
        // CanExecute depends on external state (e.g. SelectedItem) never re-enables,
        // because nothing raises a plain event. RaiseCanExecuteChanged forces a requery
        // for the _isExecuting transitions during Execute.
        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public void RaiseCanExecuteChanged() => CommandManager.InvalidateRequerySuggested();
    }
}
