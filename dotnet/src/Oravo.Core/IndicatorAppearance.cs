namespace Oravo.Core;

/// <summary>What the recording indicator shows for a state. Pure, so it is testable anywhere.</summary>
public readonly record struct IndicatorLook(bool Visible, string Label, uint DotColor)
{
    // Win32 COLORREF is 0x00BBGGRR.
    public static uint Rgb(byte r, byte g, byte b) => (uint)(r | (g << 8) | (b << 16));

    public static readonly uint Red = Rgb(255, 59, 48);
    public static readonly uint DarkRed = Rgb(122, 29, 24);
    public static readonly uint Amber = Rgb(255, 176, 32);

    /// <param name="bright">The recording dot pulses between bright and dark red.</param>
    public static IndicatorLook For(DictationState state, bool bright) => state switch
    {
        DictationState.Recording => new IndicatorLook(true, "Recording", bright ? Red : DarkRed),
        DictationState.Transcribing => new IndicatorLook(true, "Transcribing…", Amber),
        _ => new IndicatorLook(false, "", 0),
    };
}

/// <summary>Pixel layout of the pill at a given display scale (1.0 = 96 dpi).</summary>
public readonly record struct IndicatorLayout(
    int Width, int Height, int DotLeft, int DotTop, int DotSize, int TextLeft, int TextRightPadding, int FontHeight, int Top)
{
    public const int BaseDpi = 96;

    public static IndicatorLayout ForDpi(int dpi)
    {
        var s = Math.Max(dpi, BaseDpi / 2) / (double)BaseDpi;
        int Px(int value) => (int)Math.Round(value * s);
        return new IndicatorLayout(
            Width: Px(168), Height: Px(34), DotLeft: Px(13), DotTop: Px(10), DotSize: Px(15),
            TextLeft: Px(38), TextRightPadding: Px(10), FontHeight: Px(15), Top: Px(20));
    }
}
