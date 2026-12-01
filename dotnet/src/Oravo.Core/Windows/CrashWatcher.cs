using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Oravo.Core.Windows;

/// <summary>Shows a message if the tray app crashes.</summary>
/// <remarks>
/// A crashing program cannot be relied on to say so itself: a fault in a graphics driver or other
/// native code ends it at once. So a second, small process waits for the app to end and looks at how
/// it did. For errors the app can still see, it first sends the reason through that process's standard
/// input.
/// </remarks>
public sealed class CrashWatcher
{
    /// <summary>The argument that makes the app act as the watcher process (see <see cref="Watch"/>).</summary>
    public const string Argument = "--crash-watch";

    /// <summary>The exit code of a program stopped with Ctrl+C or by closing its terminal.</summary>
    private const uint ControlCExit = 0xC000013A;

    /// <summary>What .NET programs and PowerShell's Stop-Process give a program they end (-1).</summary>
    private const uint KilledExit = 0xFFFFFFFF;

    private readonly Process _watcher;

    private CrashWatcher(Process watcher) => _watcher = watcher;

    /// <summary>Start watching this process.</summary>
    /// <exception cref="Win32Exception">The watcher could not be started.</exception>
    public static CrashWatcher Start(string executable)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true, // a console of its own, so Ctrl+C in a terminal does not reach it
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        return new CrashWatcher(Process.Start(start)
                                ?? throw new Win32Exception("Could not start the crash watcher."));
    }

    /// <summary>Say why the app is about to end.</summary>
    public void Report(string reason)
    {
        try
        {
            _watcher.StandardInput.WriteLine(reason);
            _watcher.StandardInput.Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The watcher is gone; there is no one to tell.
        }
    }

    /// <summary>The watcher process: wait for the app, and show a message if it crashed.</summary>
    public static int Watch(string processId)
    {
        if (!int.TryParse(processId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return 1;
        using var input = Console.OpenStandardInput();
        Run(id, input, ProcessConsole.ShowMessage);
        return 0;
    }

    internal static void Run(int processId, Stream input, Action<string> show)
    {
        int? exitCode = null;
        try
        {
            using var app = Process.GetProcessById(processId);
            _ = app.SafeHandle; // held from now on, so the exit code can be read afterwards
            app.WaitForExit();
            exitCode = app.ExitCode;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Already gone, or not to be waited for: only a reason it sent can tell of a crash.
        }

        // The app has ended, so what it sent is all there. Do not wait for the pipe to close, in case
        // another program holds its other end.
        var reader = new StreamReader(input, new UTF8Encoding(false));
        var line = Task.Run(reader.ReadLine);
        var reason = line.Wait(TimeSpan.FromSeconds(2)) ? line.Result : null;

        if (exitCode is { } code ? IsCrash(code) : reason is not null) show(Message(exitCode, reason));
    }

    /// <summary>
    /// True for the exit codes of a crash, which Windows and .NET give with the highest bit set. Quit,
    /// reported errors, ending the program from outside and signing out are not crashes.
    /// </summary>
    internal static bool IsCrash(int exitCode) =>
        unchecked((uint)exitCode) is var code && code >= 0x80000000 && code is not (ControlCExit or KilledExit);

    internal static string Message(int? exitCode, string? reason)
    {
        var detail = reason ?? (exitCode is { } code ? $"Error code 0x{unchecked((uint)code):X8}" : "");
        if (detail.Length > 300) detail = detail[..300] + "…";
        return "Oravo stopped because of an error, so dictation is off. Start Oravo again.\n\n" +
               detail +
               "\n\nMore details may be in Windows Event Viewer, under Windows Logs > Application.";
    }
}
