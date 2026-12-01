using System.Runtime.InteropServices;

namespace Oravo.Core.Windows;

/// <summary>
/// This process's relationship to a console window. The app is a console program that asks Windows
/// not to create a console for it (see app.manifest), so it has one only when started from a terminal.
/// </summary>
public static class ProcessConsole
{
    private const int StdOutputHandle = -11;
    private const uint MbIconWarning = 0x30, MbSetForeground = 0x10000;
    private const uint MbYesNo = 0x4, MbIconQuestion = 0x20, MbDefaultSecond = 0x100, MbTopmost = 0x40000;
    private const int IdYes = 6;

    [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList(uint[] processList, uint count);
    [DllImport("kernel32.dll")] private static extern bool AllocConsole();
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll")] private static extern nint GetStdHandle(int handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    private static uint ProcessCount => OperatingSystem.IsWindows() ? GetConsoleProcessList(new uint[1], 1) : 0;

    /// <summary>True if this process is attached to a console.</summary>
    public static bool IsAttached => ProcessCount > 0;

    /// <summary>
    /// Close a console that was created just for this process. Versions of Windows older than 11 24H2
    /// ignore the manifest setting and create one; a terminal shared with other processes is kept.
    /// </summary>
    public static void ReleaseIfOwned()
    {
        if (ProcessCount == 1) FreeConsole();
    }

    /// <summary>
    /// Create a console if there is nowhere for output to go, so that a command started from a
    /// shortcut is visible (and can be stopped). Redirected output is left alone.
    /// </summary>
    public static void EnsureAttached()
    {
        if (!OperatingSystem.IsWindows() || IsAttached) return;
        var output = GetStdHandle(StdOutputHandle);
        if (output is 0 or -1) AllocConsole();
    }

    /// <summary>Ask a yes-or-no question in a message box. "No" is the default answer.</summary>
    public static bool Confirm(string question) =>
        OperatingSystem.IsWindows() && MessageBoxW(
            0, question, "Oravo",
            MbYesNo | MbIconQuestion | MbDefaultSecond | MbSetForeground | MbTopmost) == IdYes;

    /// <summary>Show a message box, for problems that occur when there is no console to print to.</summary>
    public static void ShowMessage(string text)
    {
        if (OperatingSystem.IsWindows())
            MessageBoxW(0, text, "Oravo", MbIconWarning | MbSetForeground | MbTopmost);
    }
}
