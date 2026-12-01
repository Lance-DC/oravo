using System.Runtime.InteropServices;

namespace Oravo.Core.Windows;

/// <summary>The clipboard could not be opened, because another program is holding it.</summary>
public sealed class ClipboardBusyException(string message) : IOException(message);

/// <summary>
/// Inserts text by pasting: the text goes on the clipboard, Ctrl+V is pressed, and the previous
/// clipboard contents are put back.
/// </summary>
/// <remarks>
/// The text is marked so that Windows keeps it out of clipboard history (Win+V) and cloud clipboard
/// sync, and so that clipboard managers that honour the convention ignore it; password managers
/// use the same formats. Most clipboard contents are restored, including text, rich text, images
/// and copied files. Contents that cannot be copied (some old image formats) are lost. Restoring
/// waits <see cref="RestoreDelayMilliseconds"/> after Ctrl+V, because the target program reads the
/// clipboard when it handles the keystroke; it is skipped if something else changed the clipboard
/// meanwhile, such as the user copying something.
/// </remarks>
public static class ClipboardPaster
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const long MaxSavedBytes = 64L << 20;
    private const ushort VkControl = 0x11, VkV = 0x56;
    private static readonly nint HwndMessage = -3;

    // Clipboard formats that hold GDI handles, not memory, and cannot be copied as bytes.
    private static readonly HashSet<uint> HandleFormats = [2, 3, 9, 14, 0x80, 0x82, 0x83, 0x8E];

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint data);
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string? title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);

    /// <summary>How long to wait after Ctrl+V before the previous clipboard contents are put back.</summary>
    public static int RestoreDelayMilliseconds { get; set; } = 500;

    /// <summary>The key presses for Ctrl+V.</summary>
    internal static readonly KeyEvent[] CtrlV =
    [
        new(VkControl, 0, 0),
        new(VkV, 0, 0),
        new(VkV, 0, TextInjection.KeyEventKeyUp),
        new(VkControl, 0, TextInjection.KeyEventKeyUp),
    ];

    /// <summary>Paste the text into the focused window.</summary>
    /// <exception cref="ClipboardBusyException">Another program is holding the clipboard.</exception>
    public static void Paste(string text, Action<string>? log = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Pasting is only implemented for Windows.");
        if (text.Length == 0) return;
        log ??= Console.WriteLine;

        List<(uint Format, byte[] Data)>? saved = null;
        uint ours = 0;
        WithClipboard(() =>
        {
            saved = Save();
            EmptyClipboard();
            SetBytes(CfUnicodeText, System.Text.Encoding.Unicode.GetBytes(text + "\0"));
            var zero = BitConverter.GetBytes(0);
            SetBytes(RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing"), zero);
            SetBytes(RegisterClipboardFormatW("CanIncludeInClipboardHistory"), zero);
            SetBytes(RegisterClipboardFormatW("CanUploadToCloudClipboard"), zero);
        });
        ours = GetClipboardSequenceNumber();

        SendInputTyper.SendKeys(CtrlV);
        Thread.Sleep(RestoreDelayMilliseconds);

        // Leave the clipboard alone if something else has been copied since.
        if (GetClipboardSequenceNumber() != ours) return;
        try
        {
            WithClipboard(() =>
            {
                EmptyClipboard(); // also removes the dictated text if nothing is restored
                if (saved is null)
                {
                    log("[oravo] the previous clipboard contents were too large to keep, so they were cleared");
                    return;
                }

                foreach (var (format, data) in saved) SetBytes(format, data);
            });
        }
        catch (ClipboardBusyException)
        {
            log("[oravo] could not put the previous clipboard contents back: the clipboard was busy");
        }
    }

    /// <summary>Copy every format that can be copied, or null if the contents are too large.</summary>
    private static List<(uint, byte[])>? Save()
    {
        var saved = new List<(uint, byte[])>();
        long total = 0;
        for (var format = EnumClipboardFormats(0); format != 0; format = EnumClipboardFormats(format))
        {
            if (HandleFormats.Contains(format) || format is >= 0x200 and <= 0x3FF) continue;
            var handle = GetClipboardData(format);
            if (handle == 0) continue;
            var size = (long)GlobalSize(handle);
            if (size == 0) continue;
            total += size;
            if (total > MaxSavedBytes) return null;
            var pointer = GlobalLock(handle);
            if (pointer == 0) continue;
            try
            {
                var data = new byte[size];
                Marshal.Copy(pointer, data, 0, (int)size);
                saved.Add((format, data));
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }

        return saved;
    }

    private static void SetBytes(uint format, byte[] data)
    {
        var memory = GlobalAlloc(GmemMoveable, (nuint)Math.Max(1, data.Length));
        if (memory == 0) throw new OutOfMemoryException("Could not allocate clipboard memory.");
        var pointer = GlobalLock(memory);
        Marshal.Copy(data, 0, pointer, data.Length);
        GlobalUnlock(memory);
        // On success the clipboard owns the memory; otherwise it is still ours to free.
        if (SetClipboardData(format, memory) == 0) GlobalFree(memory);
    }

    /// <summary>
    /// Open the clipboard, run the action and close it again. The clipboard needs an owner window; a
    /// hidden message-only window is created for each use and destroyed straight after, so other
    /// programs are never kept waiting for a window that is not processing messages.
    /// </summary>
    private static void WithClipboard(Action action)
    {
        var owner = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, HwndMessage, 0, 0, 0);
        if (owner == 0) throw new IOException($"Could not create a clipboard window (error {Marshal.GetLastWin32Error()}).");
        try
        {
            var opened = false;
            for (var attempt = 0; attempt < 20 && !(opened = OpenClipboard(owner)); attempt++) Thread.Sleep(25);
            if (!opened) throw new ClipboardBusyException("The clipboard is in use by another program.");
            try
            {
                action();
            }
            finally
            {
                CloseClipboard();
            }
        }
        finally
        {
            DestroyWindow(owner);
        }
    }
}
