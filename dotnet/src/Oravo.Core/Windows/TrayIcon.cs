using System.Runtime.InteropServices;

namespace Oravo.Core.Windows;

/// <summary>
/// One entry of the tray menu. An entry without text is a separator; one with children opens a submenu.
/// </summary>
public sealed record TrayMenuItem(
    string? Text, Action? Invoke = null, bool Checked = false, bool Enabled = true,
    IReadOnlyList<TrayMenuItem>? Children = null)
{
    public static readonly TrayMenuItem Separator = new((string?)null);
}

/// <summary>
/// An icon in the notification area with a menu. <see cref="Run"/> owns the calling thread until
/// <see cref="Quit"/>; the other members may be called from any thread.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const uint WmNull = 0x0000, WmDestroy = 0x0002, WmContextMenu = 0x007B, WmTimer = 0x0113;
    private const uint NinSelect = 0x0400, NinKeySelect = 0x0401;
    private const uint WmTray = 0x8000 + 1, WmUpdate = 0x8000 + 2, WmQuitApp = 0x8000 + 3;
    private const uint WsPopup = 0x80000000, WsExToolWindow = 0x80;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
    private const uint NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10, NifShowTip = 0x80;
    private const uint NiifInfo = 0x1, NiifWarning = 0x2, NotifyIconVersion4 = 4;
    private const uint MfString = 0x0, MfGrayed = 0x1, MfChecked = 0x8, MfPopup = 0x10, MfSeparator = 0x800;
    private const uint TpmRightButton = 0x2, TpmBottomAlign = 0x20, TpmReturnCmd = 0x100;
    private const int SmCxSmallIcon = 49;
    private const nuint RetryTimer = 1;
    private const uint IconId = 1;
    private static readonly nint PerMonitorAwareV2 = -4;

    private delegate nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct NotifyIconData
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int fIcon;
        public uint xHotspot, yHotspot;
        public nint hbmMask, hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern ushort RegisterClassW(ref WndClass wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClassW(string name, nint instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hwnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint hwnd, nuint id, uint ms, nint proc);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint hwnd, nuint id);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern nint CreateIconIndirect(ref IconInfo info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint hdc, ref BitmapInfoHeader info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint CreateBitmap(int width, int height, uint planes, uint bitCount, byte[] bits);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);

    private static int _classCounter;

    private readonly Func<IReadOnlyList<TrayMenuItem>> _menu;
    private readonly Action<string> _log;
    private readonly Lock _lock = new();
    private WndProc? _proc; // referenced for the life of the window so the delegate is not collected
    private nint _hwnd;
    private nint _icon;
    private uint _taskbarCreated;
    private string _tooltip;
    private (string Title, string Text, bool Warning)? _notification;
    private bool _quitRequested;
    private bool _added;
    private bool _menuOpen;

    /// <param name="tooltip">Text shown when the pointer rests on the icon.</param>
    /// <param name="menu">Builds the menu each time it is opened, so check marks are current.</param>
    public TrayIcon(string tooltip, Func<IReadOnlyList<TrayMenuItem>> menu, Action<string>? log = null)
    {
        _tooltip = tooltip;
        _menu = menu;
        _log = log ?? Console.WriteLine;
    }

    /// <summary>True while the icon is in the notification area.</summary>
    internal bool IsAdded => Volatile.Read(ref _added);

    public void SetTooltip(string text)
    {
        lock (_lock)
        {
            _tooltip = text;
            if (_hwnd != 0) PostMessageW(_hwnd, WmUpdate, 0, 0);
        }
    }

    /// <summary>Show a notification next to the icon, marked as a warning unless told otherwise.</summary>
    public void Notify(string title, string text, bool warning = true)
    {
        lock (_lock)
        {
            _notification = (title, text, warning);
            if (_hwnd != 0) PostMessageW(_hwnd, WmUpdate, 0, 0);
        }
    }

    /// <summary>Make <see cref="Run"/> remove the icon and return.</summary>
    public void Quit()
    {
        lock (_lock)
        {
            _quitRequested = true;
            if (_hwnd != 0) PostMessageW(_hwnd, WmQuitApp, 0, 0);
        }
    }

    /// <summary>Show the icon and process its messages until <see cref="Quit"/>.</summary>
    /// <exception cref="IOException">The window behind the icon could not be created.</exception>
    public void Run()
    {
        if (!OperatingSystem.IsWindows()) throw new NotSupportedException("The tray icon needs Windows.");

        // Keep the menu and icon sharp on high-DPI displays.
        try
        {
            SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        }
        catch (EntryPointNotFoundException)
        {
        }

        _proc = HandleMessage;
        var instance = GetModuleHandleW(null);
        var className = $"OravoTray{Environment.ProcessId}_{Interlocked.Increment(ref _classCounter)}";
        var wc = new WndClass
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = instance,
            lpszClassName = className,
        };
        if (RegisterClassW(ref wc) == 0)
            throw new IOException($"RegisterClassW failed (error {Marshal.GetLastWin32Error()})");

        try
        {
            // Explorer broadcasts this when the taskbar is (re)created; the icon must be added again.
            _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");

            // A hidden top-level window (a message-only window would not receive that broadcast).
            var hwnd = CreateWindowExW(WsExToolWindow, className, "Oravo tray", WsPopup, 0, 0, 0, 0, 0, 0, instance, 0);
            if (hwnd == 0)
                throw new IOException($"CreateWindowExW failed (error {Marshal.GetLastWin32Error()})");
            _icon = CreateIcon(Math.Max(16, GetSystemMetrics(SmCxSmallIcon)));

            lock (_lock)
            {
                _hwnd = hwnd;
                if (_quitRequested) PostMessageW(hwnd, WmQuitApp, 0, 0);
            }

            AddIcon(hwnd);
            while (GetMessageW(out var msg, 0, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        finally
        {
            lock (_lock) _hwnd = 0;
            if (_icon != 0) DestroyIcon(_icon);
            _icon = 0;
            UnregisterClassW(className, instance);
        }
    }

    public void Dispose() => Quit();

    private NotifyIconData NewData(nint hwnd) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = hwnd,
        uID = IconId,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private void AddIcon(nint hwnd)
    {
        var data = NewData(hwnd);
        data.uFlags = NifMessage | NifIcon | NifTip | NifShowTip;
        data.uCallbackMessage = WmTray;
        data.hIcon = _icon;
        lock (_lock) data.szTip = Limit(_tooltip, 127);

        if (!Shell_NotifyIconW(NimAdd, ref data))
        {
            // At login the taskbar may not be ready yet; try again shortly.
            SetTimer(hwnd, RetryTimer, 2000, 0);
            return;
        }

        KillTimer(hwnd, RetryTimer);
        data.uVersion = NotifyIconVersion4;
        Shell_NotifyIconW(NimSetVersion, ref data);
        Volatile.Write(ref _added, true);
        Update(hwnd); // show a notification that was requested before the icon existed
    }

    private void Update(nint hwnd)
    {
        if (!IsAdded) return;
        var data = NewData(hwnd);
        data.uFlags = NifTip | NifShowTip;
        lock (_lock)
        {
            data.szTip = Limit(_tooltip, 127);
            if (_notification is { } note)
            {
                data.uFlags |= NifInfo;
                data.szInfoTitle = Limit(note.Title, 63);
                data.szInfo = Limit(note.Text, 255);
                data.dwInfoFlags = note.Warning ? NiifWarning : NiifInfo;
                _notification = null;
            }
        }

        Shell_NotifyIconW(NimModify, ref data);
    }

    private static string Limit(string text, int length) =>
        text.Length <= length ? text : text[..(length - 1)] + "…";

    private void ShowMenu(nint hwnd, int x, int y)
    {
        if (_menuOpen) return;
        _menuOpen = true;
        var menu = CreatePopupMenu();
        try
        {
            var commands = new List<TrayMenuItem>(); // a command's number is its position here, from 1
            Fill(menu, _menu(), commands);

            // Without this the menu does not close when the user clicks elsewhere.
            SetForegroundWindow(hwnd);
            var chosen = TrackPopupMenu(menu, TpmRightButton | TpmBottomAlign | TpmReturnCmd, x, y, 0, hwnd, 0);
            PostMessageW(hwnd, WmNull, 0, 0);
            if (chosen > 0) commands[chosen - 1].Invoke?.Invoke();
        }
        finally
        {
            DestroyMenu(menu);
            _menuOpen = false;
        }
    }

    private static void Fill(nint menu, IReadOnlyList<TrayMenuItem> items, List<TrayMenuItem> commands)
    {
        foreach (var item in items)
        {
            if (item.Text is null)
            {
                AppendMenuW(menu, MfSeparator, 0, null);
                continue;
            }

            var flags = MfString | (item.Checked ? MfChecked : 0) | (item.Enabled ? 0 : MfGrayed);
            if (item.Children is { } children)
            {
                var submenu = CreatePopupMenu();
                Fill(submenu, children, commands);
                // Destroying the menu it is part of destroys it too.
                AppendMenuW(menu, flags | MfPopup, (nuint)submenu, item.Text);
            }
            else
            {
                commands.Add(item);
                AppendMenuW(menu, flags, (nuint)commands.Count, item.Text);
            }
        }
    }

    private nint HandleMessage(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        try
        {
            if (msg == _taskbarCreated && _taskbarCreated != 0)
            {
                Volatile.Write(ref _added, false);
                AddIcon(hwnd);
                return 0;
            }

            switch (msg)
            {
                case WmTray:
                    // Version 4 of the protocol: the event is in lParam, the position in wParam.
                    var what = (uint)(lParam & 0xFFFF);
                    if (what is WmContextMenu or NinSelect or NinKeySelect)
                        ShowMenu(hwnd, (short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
                    return 0;
                case WmUpdate:
                    Update(hwnd);
                    return 0;
                case WmTimer:
                    if (!IsAdded) AddIcon(hwnd);
                    return 0;
                case WmQuitApp:
                    DestroyWindow(hwnd);
                    return 0;
                case WmDestroy:
                    var data = NewData(hwnd);
                    Shell_NotifyIconW(NimDelete, ref data);
                    Volatile.Write(ref _added, false);
                    PostQuitMessage(0);
                    return 0;
                default:
                    return DefWindowProcW(hwnd, msg, wParam, lParam);
            }
        }
        catch (Exception ex)
        {
            // An exception must not escape into Windows' message dispatch.
            _log($"[oravo] tray menu error: {ex.Message}");
            return 0;
        }
    }

    private static nint CreateIcon(int size)
    {
        var header = new BitmapInfoHeader
        {
            biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            biWidth = size,
            biHeight = -size, // top row first
            biPlanes = 1,
            biBitCount = 32,
        };
        var color = CreateDIBSection(0, ref header, 0, out var bits, 0, 0);
        if (color == 0) throw new IOException("Could not create the tray icon bitmap.");
        Marshal.Copy(TrayIconImage.Render(size), 0, bits, size * size);

        // The mask is ignored for a bitmap with transparency, but must exist. Its rows are 16-bit aligned.
        var mask = CreateBitmap(size, size, 1, 1, new byte[(size + 15) / 16 * 2 * size]);
        var info = new IconInfo { fIcon = 1, hbmMask = mask, hbmColor = color };
        var icon = CreateIconIndirect(ref info);
        DeleteObject(mask);
        DeleteObject(color);
        return icon != 0 ? icon : throw new IOException("Could not create the tray icon.");
    }
}
