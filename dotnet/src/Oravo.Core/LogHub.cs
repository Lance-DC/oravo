using System.Text;

namespace Oravo.Core;

/// <summary>
/// Collects console output in memory so it can be shown later: it keeps the most recent lines and
/// forwards new ones to subscribers. Nothing is written to disk, because the output contains what
/// the user dictated.
/// </summary>
public sealed class LogHub : TextWriter
{
    private readonly TextWriter? _passThrough;
    private readonly int _capacity;
    private readonly Lock _lock = new();
    private readonly Queue<string> _lines = new();
    private readonly StringBuilder _partial = new();
    private readonly List<Action<string>> _subscribers = [];

    /// <param name="passThrough">A writer that also receives everything, such as the real console.</param>
    /// <param name="capacity">How many complete lines to keep.</param>
    public LogHub(TextWriter? passThrough = null, int capacity = 500)
    {
        _passThrough = passThrough;
        _capacity = capacity;
    }

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        lock (_lock)
        {
            _passThrough?.Write(value);
            Append(value);
        }
    }

    public override void Write(string? value)
    {
        if (value is null) return;
        lock (_lock)
        {
            _passThrough?.Write(value);
            foreach (var c in value) Append(c);
        }
    }

    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    public override void Flush()
    {
        lock (_lock) _passThrough?.Flush();
    }

    /// <summary>
    /// Pass the kept lines to <paramref name="onLine"/>, then every new line, in order. It is called
    /// while the hub is locked, so it must only hand the line off and return.
    /// </summary>
    /// <returns>Dispose to stop receiving lines.</returns>
    public IDisposable Subscribe(Action<string> onLine)
    {
        lock (_lock)
        {
            foreach (var line in _lines) onLine(line);
            _subscribers.Add(onLine);
        }

        return new Subscription(this, onLine);
    }

    private void Append(char c)
    {
        if (c != '\n')
        {
            _partial.Append(c);
            return;
        }

        var line = _partial.ToString().TrimEnd('\r');
        _partial.Clear();
        _lines.Enqueue(line);
        while (_lines.Count > _capacity) _lines.Dequeue();
        foreach (var subscriber in _subscribers) subscriber(line);
    }

    private sealed class Subscription(LogHub hub, Action<string> onLine) : IDisposable
    {
        public void Dispose()
        {
            lock (hub._lock) hub._subscribers.Remove(onLine);
        }
    }
}
