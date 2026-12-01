namespace Oravo.Core;

/// <summary>
/// Allows one dictating Oravo per Windows session: two would both react to the hotkey and type every
/// phrase twice.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    public const string AlreadyRunning =
        "Oravo is already running. Look for its icon in the notification area (it may be in the overflow menu).";

    private readonly Mutex _mutex;

    private SingleInstance(Mutex mutex) => _mutex = mutex;

    /// <summary>Claim the name, or return null if another holder exists. Dispose to release it.</summary>
    public static SingleInstance? TryAcquire(string name = @"Local\Oravo.Dictation")
    {
        // The existence of the named object is the claim, so no thread has to own the mutex.
        var mutex = new Mutex(false, name, out var createdNew);
        if (createdNew) return new SingleInstance(mutex);
        mutex.Dispose();
        return null;
    }

    public void Dispose() => _mutex.Dispose();
}
