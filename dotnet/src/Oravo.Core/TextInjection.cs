namespace Oravo.Core;

/// <summary>One key event for SendInput: virtual key, scan code (a UTF-16 unit for Unicode events) and flags.</summary>
public readonly record struct KeyEvent(ushort VirtualKey, ushort Scan, uint Flags);

/// <summary>Turns text into key events. Pure, so it is testable anywhere.</summary>
public static class TextInjection
{
    public const uint KeyEventKeyUp = 0x0002;
    public const uint KeyEventUnicode = 0x0004;
    public const ushort VkReturn = 0x0D;
    public const ushort VkTab = 0x09;

    public static List<KeyEvent> BuildEvents(string text)
    {
        var events = new List<KeyEvent>(text.Length * 2);
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\n':
                    events.Add(new KeyEvent(VkReturn, 0, 0));
                    events.Add(new KeyEvent(VkReturn, 0, KeyEventKeyUp));
                    break;
                case '\t':
                    events.Add(new KeyEvent(VkTab, 0, 0));
                    events.Add(new KeyEvent(VkTab, 0, KeyEventKeyUp));
                    break;
                default:
                    // Unicode keystrokes take UTF-16 code units; a C# char already is one, so
                    // characters outside the BMP arrive as surrogate pairs, as Windows expects.
                    events.Add(new KeyEvent(0, ch, KeyEventUnicode));
                    events.Add(new KeyEvent(0, ch, KeyEventUnicode | KeyEventKeyUp));
                    break;
            }
        }

        return events;
    }
}
