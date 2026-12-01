using System.Runtime.InteropServices;

namespace Oravo.Core.Windows;

/// <summary>
/// A small always-on-top pill that shows when Oravo is recording or transcribing.
/// </summary>
/// <remarks>
/// Oravo types into whichever window has keyboard focus, so the overlay must never take focus. It is
/// a raw Win32 window created with WS_EX_NOACTIVATE, shown with SW_SHOWNOACTIVATE, and click-through.
/// It runs its own message loop on a background thread and is sized for the display's DPI.
/// Thread-safe: call <see cref="Set"/> from any thread.
/// </remarks>
public sealed class RecordingIndicator : IDisposable
{
    private const uint WmDestroy = 0x0002, WmPaint = 0x000F, WmEraseBkgnd = 0x0014, WmNcHitTest = 0x0084, WmTimer = 0x0113;
    private const uint WmState = 0x8000 + 1, WmQuitApp = 0x8000 + 2;
    private const uint WsPopup = 0x80000000;
    private const uint WsExTopmost = 0x8, WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExLayered = 0x80000, WsExNoActivate = 0x08000000;
    private const int SwHide = 0, SwShowNoActivate = 4;
    private const uint SwpNoSize = 0x1, SwpNoMove = 0x2, SwpNoActivate = 0x10;
    private const uint LwaColorKey = 0x1;
    private const uint SrcCopy = 0x00CC0020;
    private const int Transparent = 1, NullPen = 8;
    private const uint DtFlags = 0x0 | 0x4 | 0x20 | 0x800; // left, vcenter, single line, no prefix
    private const int PulseMilliseconds = 500;
    private const long HtTransparent = -1;
    private static readonly nint HwndTopmost = -1;
    private static readonly nint PerMonitorAwareV2 = -4;

    private static readonly uint KeyColor = IndicatorLook.Rgb(1, 1, 1); // made transparent, so the pill has rounded ends
    private static readonly uint BodyColor = IndicatorLook.Rgb(31, 31, 31);
    private static readonly uint BorderColor = IndicatorLook.Rgb(110, 110, 110); // keeps the pill visible on dark windows
    private static readonly uint WhiteColor = IndicatorLook.Rgb(255, 255, 255);

    private delegate nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public nint hdc;
        public int fErase;
        public Rect rcPaint;
        public int fRestore, fIncUpdate;
        public long reserved0, reserved1, reserved2, reserved3; // rgbReserved[32]
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClass
    {
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public nint lpszMenuName;
        public string lpszClassName;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern ushort RegisterClassW(ref WndClass wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string name, nint instance);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);
    [DllImport("user32.dll")] private static extern nint BeginPaint(nint hwnd, out PaintStruct ps);
    [DllImport("user32.dll")] private static extern bool EndPaint(nint hwnd, ref PaintStruct ps);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint hwnd, nuint id, uint ms, nint proc);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(nint hdc, string text, int count, ref Rect rect, uint format);
    [DllImport("user32.dll")] private static extern int FillRect(nint hdc, ref Rect rect, nint brush);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hwnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern nint CreatePen(int style, int width, uint color);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint hdc, int w, int h);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint hdc, nint obj);
    [DllImport("gdi32.dll")] private static extern nint GetStockObject(int index);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern bool RoundRect(nint hdc, int l, int t, int r, int b, int rw, int rh);
    [DllImport("gdi32.dll")] private static extern bool Ellipse(nint hdc, int l, int t, int r, int b);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint hdc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint hdc, uint color);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint hdc, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);

    private static int _classCounter;

    private readonly Action<string> _log;
    private readonly Lock _lock = new();
    private readonly ManualResetEventSlim _ready = new();
    private Thread? _thread;
    private WndProc? _proc; // referenced for the life of the window so the delegate is not collected
    private nint _hwnd;
    private DictationState _requested = DictationState.Idle; // latest state, applied once the window exists
    private DictationState _shown = DictationState.Idle;
    private bool _bright = true;
    private IndicatorLayout _layout = IndicatorLayout.ForDpi(IndicatorLayout.BaseDpi);
    private string _className = "";

    public RecordingIndicator(Action<string>? log = null) => _log = log ?? Console.WriteLine;

    /// <summary>The title of the indicator window (used to find it in tests).</summary>
    public const string WindowTitle = "Oravo recording indicator";

    /// <summary>Handle of the window, or 0 before it exists or after it is closed.</summary>
    internal nint Handle
    {
        get
        {
            lock (_lock) return _hwnd;
        }
    }

    /// <summary>Create the window. Returns once it exists or failed (a failure is logged, never thrown).</summary>
    public void Start()
    {
        if (!OperatingSystem.IsWindows() || _thread is not null) return;
        _thread = new Thread(Run) { Name = "oravo-indicator", IsBackground = true };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>Show "recording" or "transcribing", or hide the pill when idle.</summary>
    public void Set(DictationState state)
    {
        nint hwnd;
        lock (_lock)
        {
            _requested = state;
            hwnd = _hwnd;
        }

        if (hwnd != 0) PostMessageW(hwnd, WmState, (nuint)state, 0);
    }

    public void Dispose()
    {
        nint hwnd;
        lock (_lock) hwnd = _hwnd;
        if (hwnd != 0) PostMessageW(hwnd, WmQuitApp, 0, 0);
        _thread?.Join(TimeSpan.FromSeconds(2));
    }

    private void Run()
    {
        try
        {
            Loop();
        }
        catch (Exception ex)
        {
            _log($"[oravo] recording indicator unavailable: {ex.Message}");
        }
        finally
        {
            _ready.Set();
        }
    }

    private void Loop()
    {
        // Draw sharply on high-DPI displays instead of being bitmap-scaled by Windows. This applies
        // only to this thread's windows, and is skipped on Windows versions that lack the call.
        try
        {
            SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        }
        catch (EntryPointNotFoundException)
        {
        }

        _proc = HandleMessage;
        var instance = GetModuleHandleW(null);
        _className = $"OravoIndicator{Environment.ProcessId}_{Interlocked.Increment(ref _classCounter)}";
        var wc = new WndClass
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = instance,
            lpszClassName = _className,
        };
        if (RegisterClassW(ref wc) == 0)
            throw new IOException($"RegisterClassW failed (error {Marshal.GetLastWin32Error()})");

        try
        {
            // Create at the base size first so the window's DPI can be read, then resize and centre.
            var hwnd = CreateWindowExW(
                WsExTopmost | WsExTransparent | WsExToolWindow | WsExLayered | WsExNoActivate,
                _className, WindowTitle, WsPopup, 0, 0, _layout.Width, _layout.Height, 0, 0, instance, 0);
            if (hwnd == 0)
                throw new IOException($"CreateWindowExW failed (error {Marshal.GetLastWin32Error()})");

            var dpi = TryGetDpi(hwnd);
            _layout = IndicatorLayout.ForDpi(dpi);
            SetWindowPos(hwnd, HwndTopmost, (GetSystemMetrics(0) - _layout.Width) / 2, _layout.Top,
                _layout.Width, _layout.Height, SwpNoActivate);
            SetLayeredWindowAttributes(hwnd, KeyColor, 0, LwaColorKey);
            SetTimer(hwnd, 1, PulseMilliseconds, 0);

            DictationState pending;
            lock (_lock)
            {
                _hwnd = hwnd;
                pending = _requested;
            }

            if (pending != DictationState.Idle) Apply(hwnd, pending);
            _ready.Set();

            while (GetMessageW(out var msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        finally
        {
            lock (_lock) _hwnd = 0;
            UnregisterClassW(_className, instance);
        }
    }

    private static int TryGetDpi(nint hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            return dpi == 0 ? IndicatorLayout.BaseDpi : (int)dpi;
        }
        catch (EntryPointNotFoundException)
        {
            return IndicatorLayout.BaseDpi;
        }
    }

    private void Apply(nint hwnd, DictationState state)
    {
        _shown = state;
        _bright = true;
        if (state == DictationState.Idle)
        {
            ShowWindow(hwnd, SwHide);
            return;
        }

        ShowWindow(hwnd, SwShowNoActivate); // shown without taking focus
        SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        InvalidateRect(hwnd, 0, false);
    }

    private nint HandleMessage(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case WmState:
                Apply(hwnd, (DictationState)(int)wParam);
                return 0;
            case WmTimer:
                if (_shown == DictationState.Recording)
                {
                    _bright = !_bright;
                    InvalidateRect(hwnd, 0, false);
                }

                return 0;
            case WmPaint:
                Paint(hwnd);
                return 0;
            case WmEraseBkgnd:
                return 1;
            case WmNcHitTest:
                return (nint)HtTransparent; // clicks pass through to the window underneath
            case WmQuitApp:
                DestroyWindow(hwnd);
                return 0;
            case WmDestroy:
                PostQuitMessage(0);
                return 0;
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private void Paint(nint hwnd)
    {
        var l = _layout;
        var look = IndicatorLook.For(_shown, _bright);
        var hdc = BeginPaint(hwnd, out var ps);

        // Draw off-screen and copy once, so the pulse does not flicker.
        var mem = CreateCompatibleDC(hdc);
        var bmp = CreateCompatibleBitmap(hdc, l.Width, l.Height);
        var oldBmp = SelectObject(mem, bmp);
        var keyBrush = CreateSolidBrush(KeyColor);
        var full = new Rect { Left = 0, Top = 0, Right = l.Width, Bottom = l.Height };
        FillRect(mem, ref full, keyBrush);

        var borderPen = CreatePen(0, Math.Max(1, l.Height / 34), BorderColor);
        var oldPen = SelectObject(mem, borderPen);
        var bodyBrush = CreateSolidBrush(BodyColor);
        var oldBrush = SelectObject(mem, bodyBrush);
        RoundRect(mem, 0, 0, l.Width, l.Height, l.Height, l.Height);

        SelectObject(mem, GetStockObject(NullPen)); // no outline on the dot
        var dotBrush = CreateSolidBrush(look.DotColor);
        SelectObject(mem, dotBrush);
        Ellipse(mem, l.DotLeft, l.DotTop, l.DotLeft + l.DotSize, l.DotTop + l.DotSize);

        var font = CreateFontW(-l.FontHeight, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        var oldFont = SelectObject(mem, font);
        SetBkMode(mem, Transparent);
        SetTextColor(mem, WhiteColor);
        var textRect = new Rect { Left = l.TextLeft, Top = 0, Right = l.Width - l.TextRightPadding, Bottom = l.Height };
        DrawTextW(mem, look.Label, -1, ref textRect, DtFlags);
        BitBlt(hdc, 0, 0, l.Width, l.Height, mem, 0, 0, SrcCopy);

        SelectObject(mem, oldFont);
        SelectObject(mem, oldBrush);
        SelectObject(mem, oldPen);
        SelectObject(mem, oldBmp);
        foreach (var handle in new[] { font, dotBrush, bodyBrush, borderPen, keyBrush, bmp }) DeleteObject(handle);
        DeleteDC(mem);
        EndPaint(hwnd, ref ps);
    }
}
