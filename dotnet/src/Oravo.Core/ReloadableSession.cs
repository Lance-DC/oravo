namespace Oravo.Core;

/// <summary>
/// Starts a session from settings, and replaces it when the settings are reloaded. One load runs at a
/// time, in the background. Settings that fail their checks leave the running session alone.
/// </summary>
public sealed class ReloadableSession<TSettings> : IDisposable
    where TSettings : class
{
    private readonly Func<bool, TSettings> _prepare;
    private readonly Func<TSettings, IDisposable> _start;
    private readonly Action _starting;
    private readonly Action<TSettings> _ready;
    private readonly Action<Exception, TSettings?> _failed;
    private readonly Lock _lock = new();
    private Task _load = Task.CompletedTask;
    private IDisposable? _session; // only touched by the load task, or after it has finished
    private TSettings? _current;
    private bool _disposed;

    /// <param name="prepare">
    /// Read and check the settings, throwing if they cannot be used. Its argument is true when a
    /// session is running that would be replaced.
    /// </param>
    /// <param name="start">Start a session with checked settings.</param>
    /// <param name="starting">Called before the old session, if any, is closed.</param>
    /// <param name="ready">Called when the new session is running.</param>
    /// <param name="failed">
    /// Called with the error, and with the settings of the session still running (null if none is).
    /// </param>
    public ReloadableSession(
        Func<bool, TSettings> prepare,
        Func<TSettings, IDisposable> start,
        Action starting,
        Action<TSettings> ready,
        Action<Exception, TSettings?> failed)
    {
        _prepare = prepare;
        _start = start;
        _starting = starting;
        _ready = ready;
        _failed = failed;
    }

    /// <summary>The settings of the session now running; null if none is.</summary>
    public TSettings? Current => Volatile.Read(ref _current);

    public bool IsBusy
    {
        get
        {
            lock (_lock) return !_load.IsCompleted;
        }
    }

    /// <summary>Load or reload. While a load is running, this returns that one instead.</summary>
    public Task Load()
    {
        lock (_lock)
        {
            if (!_disposed && _load.IsCompleted) _load = Task.Run(Replace);
            return _load;
        }
    }

    public void Dispose()
    {
        Task load;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            load = _load;
        }

        // A session still starting after this long is left for the process exit to clean up.
        if (!load.Wait(TimeSpan.FromMinutes(1))) return;
        _session?.Dispose();
        _session = null;
    }

    private void Replace()
    {
        TSettings settings;
        try
        {
            settings = _prepare(_session is not null);
        }
        catch (Exception ex)
        {
            _failed(ex, _current);
            return;
        }

        try
        {
            _starting();

            // The old session goes first: two would both react to the hotkey, and both hold a model.
            var old = _session;
            _session = null;
            _current = null;
            old?.Dispose();

            _session = _start(settings);
            _current = settings;
            _ready(settings);
        }
        catch (Exception ex)
        {
            _failed(ex, _current);
        }
    }
}
