using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Oravo.Core.Windows;

/// <summary>
/// "Open console" for the tray app: shows the collected output in a console window.
/// </summary>
/// <remarks>
/// Closing a console window ends the process that owns it. So the window belongs to a second, small
/// process that only prints the lines it is sent: closing it leaves dictation running. The lines go
/// through that process's standard input, a private pipe, and the process exits when the pipe closes.
/// </remarks>
public sealed class ConsoleViewer : IDisposable
{
    /// <summary>The argument that makes the app act as the viewer process (see <see cref="RunViewer"/>).</summary>
    public const string Argument = "--console-view";

    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    private const uint ShareReadWrite = 0x3, OpenExisting = 3;

    [DllImport("kernel32.dll")] private static extern bool AllocConsole();
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool SetConsoleTitleW(string title);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool WriteConsoleW(SafeFileHandle console, string text, int length, out int written, nint reserved);

    private readonly LogHub _log;
    private readonly string _executable;
    private readonly Lock _lock = new();
    private Process? _process;
    private IDisposable? _subscription;
    private BlockingCollection<string>? _queue;

    public ConsoleViewer(LogHub log, string executable)
    {
        _log = log;
        _executable = executable;
    }

    /// <summary>Open the console window. An already open one is replaced, which brings it to the front.</summary>
    public void Open()
    {
        lock (_lock)
        {
            Close();
            var process = Process.Start(new ProcessStartInfo(_executable, Argument)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                StandardInputEncoding = new UTF8Encoding(false),
            }) ?? throw new IOException("Could not start the console window.");

            // A separate thread does the writing: selecting text in a console window pauses its
            // process, and that must never stall dictation.
            var queue = new BlockingCollection<string>();
            new Thread(() => Send(process.StandardInput, queue)) { Name = "oravo-console", IsBackground = true }.Start();
            _process = process;
            _queue = queue;
            _subscription = _log.Subscribe(queue.Add);
        }
    }

    public void Dispose()
    {
        lock (_lock) Close();
    }

    private void Close()
    {
        _subscription?.Dispose();
        _subscription = null;
        _queue?.CompleteAdding();
        _queue = null;
        if (_process is null) return;
        try
        {
            _process.Kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The window was already closed.
        }

        _process.Dispose();
        _process = null;
    }

    private static void Send(StreamWriter input, BlockingCollection<string> queue)
    {
        try
        {
            foreach (var line in queue.GetConsumingEnumerable())
            {
                input.WriteLine(line);
                input.Flush();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The window was closed.
        }
    }

    /// <summary>The viewer process: open a console window and print standard input until it ends.</summary>
    public static int RunViewer()
    {
        if (!OperatingSystem.IsWindows()) return 1;
        var input = Console.OpenStandardInput(); // taken before the console changes

        // Never print into a terminal inherited from the main process: closing our own window must be safe.
        FreeConsole();
        if (!AllocConsole()) return 1;
        SetConsoleTitleW("Oravo console");
        using var output = CreateFileW("CONOUT$", GenericRead | GenericWrite, ShareReadWrite, 0, OpenExisting, 0, 0);
        if (output.IsInvalid) return 1;

        void Print(string line) => WriteConsoleW(output, line + "\r\n", line.Length + 2, out _, 0);
        Print("Closing this window does not quit Oravo. To quit, use the tray icon.");
        Print("");

        using var reader = new StreamReader(input, new UTF8Encoding(false));
        while (reader.ReadLine() is { } line) Print(line);
        return 0;
    }
}
