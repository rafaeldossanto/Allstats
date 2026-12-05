using System.Windows.Threading;

namespace Allstats.App.Infrastructure;

/// <summary>Runs code on the UI thread. Scheduler and settings events arrive on other threads and go through here.</summary>
public interface IUiDispatcher
{
    /// <summary>Runs <paramref name="action"/> on the UI thread: at once when already there, otherwise queued.</summary>
    void Post(Action action);
}

/// <summary><see cref="IUiDispatcher"/> over a WPF <see cref="Dispatcher"/>.</summary>
public sealed class WpfUiDispatcher : IUiDispatcher
{
    private readonly Dispatcher _dispatcher;

    /// <summary>Creates the dispatcher wrapper.</summary>
    public WpfUiDispatcher(Dispatcher dispatcher) => _dispatcher = dispatcher;

    /// <inheritdoc />
    public void Post(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(action);
        }
    }
}
