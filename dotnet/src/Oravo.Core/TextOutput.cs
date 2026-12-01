namespace Oravo.Core;

/// <summary>Chooses how dictated text reaches the focused window, from the type_delay_ms setting.</summary>
public static class TextOutput
{
    /// <summary>The default typing pause, also used when pasting is not possible.</summary>
    public const int SuggestedTypingDelay = 20;

    /// <summary>
    /// 0 pastes. Any other value types one character at a time with that pause. If the clipboard is
    /// busy, the text is typed instead, with the suggested pause.
    /// </summary>
    /// <param name="paste">Pastes text; throws <see cref="IOException"/> subtype <c>ClipboardBusyException</c> when it cannot.</param>
    /// <param name="type">Types text with the given pause in milliseconds.</param>
    public static Action<string> For(
        int typeDelayMs, Action<string> paste, Action<string, int> type, Func<Exception, bool> isBusy,
        Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        if (typeDelayMs > 0) return text => type(text, typeDelayMs);
        return text =>
        {
            try
            {
                paste(text);
            }
            catch (Exception ex) when (isBusy(ex))
            {
                log($"[oravo] {ex.Message} Typing the text instead.");
                type(text, SuggestedTypingDelay);
            }
        };
    }
}
