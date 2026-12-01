using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Oravo.Core.Windows;

/// <summary>
/// Global keyboard listener (a low-level hook), used for the push-to-talk hotkey. The hook callback
/// only queues the key; a separate thread delivers events in order, so a slow handler can never
/// trip Windows' hook timeout.
/// </summary>
public sealed class KeyboardHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100, WmKeyUp = 0x0101, WmSysKeyDown = 0x0104, WmSysKeyUp = 0x0105;
    private const uint WmQuit = 0x0012;
    private const uint LlkhfInjected = 0x10;

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode, scanCode, flags, time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int x, y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookExW(int idHook, HookProc proc, nint module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg msg, nint hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint threadId, uint msg, nuint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? name);

    private readonly Action<string, bool> _onKey;
    private readonly BlockingCollection<(string Name, bool Down)> _events = [];
    private readonly Thread _pump;
    private readonly Thread _hookThread;
    private readonly ManualResetEventSlim _ready = new();
    private HookProc? _proc; // kept referenced so the delegate is not collected while installed
    private uint _hookThreadId;
    private Exception? _startError;

    /// <param name="onKey">Called with the key name and true for press, false for release.</param>
    public KeyboardHook(Action<string, bool> onKey)
    {
        _onKey = onKey;
        _pump = new Thread(Pump) { Name = "oravo-keys", IsBackground = true };
        _hookThread = new Thread(HookLoop) { Name = "oravo-hook", IsBackground = true };
    }

    public bool IsAlive => _hookThread.IsAlive;

    public void Start()
    {
        _pump.Start();
        _hookThread.Start();
        _ready.Wait();
        if (_startError is not null) throw _startError;
    }

    private void HookLoop()
    {
        _hookThreadId = GetCurrentThreadId();
        _proc = Callback;
        var hook = SetWindowsHookExW(WhKeyboardLl, _proc, GetModuleHandleW(null), 0);
        if (hook == 0)
            _startError = new IOException($"Could not install the keyboard hook (error {Marshal.GetLastWin32Error()}).");
        _ready.Set();
        if (hook == 0) return;

        try
        {
            // A hook needs a message loop on its thread to be called.
            while (GetMessageW(out _, 0, 0, 0) > 0)
            {
            }
        }
        finally
        {
            UnhookWindowsHookEx(hook);
        }
    }

    private nint Callback(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            // Ignore keystrokes we typed ourselves.
            if ((data.flags & LlkhfInjected) == 0)
            {
                var message = (int)wParam;
                var name = KeyNames.FromVirtualKey(data.vkCode);
                if (name is not null && message is WmKeyDown or WmSysKeyDown) _events.Add((name, true));
                else if (name is not null && message is WmKeyUp or WmSysKeyUp) _events.Add((name, false));
            }
        }

        return CallNextHookEx(0, code, wParam, lParam);
    }

    private void Pump()
    {
        foreach (var (name, down) in _events.GetConsumingEnumerable())
        {
            try
            {
                _onKey(name, down);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[oravo] hotkey handler error: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_hookThreadId != 0) PostThreadMessageW(_hookThreadId, WmQuit, 0, 0);
        _hookThread.Join(TimeSpan.FromSeconds(2));
        _events.CompleteAdding();
        _pump.Join(TimeSpan.FromSeconds(2));
    }
}
