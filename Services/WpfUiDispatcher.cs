using System;
using System.Threading;
using System.Windows.Threading;

namespace popotranslation.Services;

// BeginInvoke keeps exceptions observable through DispatcherUnhandledException,
// matching the application's native callback boundary instead of hiding them in a Task.
internal sealed class WpfUiDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    private int _stopping;
    public bool HasThreadAccess => dispatcher.CheckAccess();
    private bool IsStopping => Volatile.Read(ref _stopping) != 0 || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished;

    public bool TryEnqueue(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (IsStopping) return false;
        try
        {
            var operation = dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (!IsStopping) callback();
            }));
            return operation.Status != DispatcherOperationStatus.Aborted;
        }
        catch (InvalidOperationException) when (IsStopping) { return false; }
    }

    public void Stop() => Interlocked.Exchange(ref _stopping, 1);
}
