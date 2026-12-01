using System.Runtime.InteropServices;

namespace Oravo.Core.Windows;

/// <summary>Typing stopped because a different window became active.</summary>
public sealed class FocusChangedException(string message) : IOException(message);

/// <summary>Types text into whatever window has focus, using SendInput.</summary>
public static class SendInputTyper
{
    private const uint InputKeyboard = 1;
    private const int ChunkEvents = 400;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint uMsg;
        public ushort wParamL, wParamH;
    }

    // MouseInput is the largest member, so it must be in the union to give INPUT its real size.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput mi;
        [FieldOffset(0)] public KeybdInput ki;
        [FieldOffset(0)] public HardwareInput hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint type;
        public InputUnion u;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    internal const string BlockedMessage =
        "Windows blocked the keystrokes. This usually means the focused window is running as " +
        "administrator, and Oravo cannot type into it.";

    /// <summary>Size of the native INPUT structure; Windows rejects the call if this is wrong.</summary>
    internal static int InputSize => Marshal.SizeOf<Input>();

    public static void TypeText(string text)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Text injection is only implemented for Windows.");
        SendEvents(TextInjection.BuildEvents(text));
    }

    /// <summary>
    /// Pause after each typed character (milliseconds). 0 sends everything in large batches.
    /// Some apps (the current Windows Notepad) cannot keep up with a burst of synthetic keystrokes.
    /// </summary>
    public static int CharacterDelayMilliseconds { get; set; }

    /// <summary>Type text with the given pause after each character (0 sends it in large batches).</summary>
    public static void TypeText(string text, int delayMilliseconds)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Text injection is only implemented for Windows.");
        SendEvents(TextInjection.BuildEvents(text), Send, GetForegroundWindow, delayMilliseconds);
    }

    /// <summary>Press keys, such as a shortcut, all at once.</summary>
    internal static void SendKeys(IReadOnlyList<KeyEvent> events) =>
        SendEvents(events, Send, GetForegroundWindow, 0);

    internal static void SendEvents(IReadOnlyList<KeyEvent> events) =>
        SendEvents(events, Send, GetForegroundWindow, CharacterDelayMilliseconds);

    /// <summary>
    /// Send the events, stopping if the active window changes. Typed text goes to whichever window
    /// is active, and a long dictation takes many seconds to type, so if the user switches windows
    /// meanwhile the rest would otherwise land somewhere else, such as a chat. The check runs before
    /// every batch, so typing only ever stops between whole characters.
    /// </summary>
    internal static void SendEvents(
        IReadOnlyList<KeyEvent> events, Func<KeyEvent[], uint> send, Func<nint> foreground, int delayMilliseconds)
    {
        var target = foreground();
        var step = delayMilliseconds > 0 ? 2 : ChunkEvents; // 2 events = one key down + up
        for (var start = 0; start < events.Count; start += step)
        {
            if (foreground() != target)
                throw new FocusChangedException(
                    $"Stopped typing because a different window became active ({Characters(events, start)} of " +
                    $"{Characters(events, events.Count)} characters typed). The full text is shown above.");

            var count = Math.Min(step, events.Count - start);
            // Keep a surrogate pair together: pause only after a complete character.
            var pause = delayMilliseconds > 0 && !char.IsHighSurrogate((char)events[start].Scan);
            var batch = new KeyEvent[count];
            for (var i = 0; i < count; i++) batch[i] = events[start + i];
            if (send(batch) != count) throw new IOException(BlockedMessage);
            if (pause) Thread.Sleep(delayMilliseconds);
        }
    }

    private static int Characters(IReadOnlyList<KeyEvent> events, int end)
    {
        var keys = 0;
        for (var i = 0; i < end; i++)
            if ((events[i].Flags & TextInjection.KeyEventKeyUp) != 0) keys++;
        return keys;
    }

    private static uint Send(KeyEvent[] events)
    {
        var batch = new Input[events.Length];
        for (var i = 0; i < events.Length; i++)
        {
            batch[i].type = InputKeyboard;
            batch[i].u.ki = new KeybdInput { wVk = events[i].VirtualKey, wScan = events[i].Scan, dwFlags = events[i].Flags };
        }

        return SendInput((uint)batch.Length, batch, InputSize);
    }
}
