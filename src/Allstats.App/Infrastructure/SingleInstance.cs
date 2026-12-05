using System.Security.Cryptography;
using System.Text;

namespace Allstats.App.Infrastructure;

/// <summary>
/// One Allstats per user (and per settings folder, so an isolated verification run can coexist with the real app).
/// The second instance signals the first to come to the front and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _activateName;
    private readonly CancellationTokenSource _stop = new();
    private EventWaitHandle? _activate;

    private SingleInstance(Mutex mutex, bool isFirst, string activateName)
    {
        _mutex = mutex;
        IsFirst = isFirst;
        _activateName = activateName;
    }

    /// <summary>Whether this process owns the app.</summary>
    public bool IsFirst { get; }

    /// <summary>Tries to become the one instance for the given key (any text; it is hashed).</summary>
    public static SingleInstance Acquire(string key)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToUpperInvariant())))[..16];
        string mutexName = $@"Local\Allstats.{hash}";
        var mutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        return new SingleInstance(mutex, createdNew, $@"Local\Allstats.{hash}.Activate");
    }

    /// <summary>Asks the first instance to come to the front.</summary>
    public void SignalFirst()
    {
        try
        {
            using EventWaitHandle handle = EventWaitHandle.OpenExisting(_activateName);
            handle.Set();
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Starts listening (first instance only): <paramref name="onActivate"/> runs on a background thread.</summary>
    public void ListenForActivation(Action onActivate)
    {
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, _activateName);
        var thread = new Thread(() =>
        {
            WaitHandle[] handles = [_activate, _stop.Token.WaitHandle];
            while (WaitHandle.WaitAny(handles) == 0)
            {
                onActivate();
            }
        })
        {
            IsBackground = true,
            Name = "Allstats.SingleInstance",
        };
        thread.Start();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        _activate?.Dispose();
        if (IsFirst)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
        }

        _mutex.Dispose();
        _stop.Dispose();
    }
}
