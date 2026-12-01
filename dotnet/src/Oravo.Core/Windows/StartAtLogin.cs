using Microsoft.Win32;

namespace Oravo.Core.Windows;

/// <summary>
/// The "start at login" setting: a value in the current user's Run registry key, which needs no
/// administrator rights and shows up in Task Manager's startup apps.
/// </summary>
public sealed class StartAtLogin
{
    private const string DefaultRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string DefaultApprovedKey =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private readonly string _runKey;
    private readonly string _approvedKey;
    private readonly string _valueName;

    /// <param name="executable">The program to start at login.</param>
    /// <param name="runKey">Registry path under the current user; changed only by tests.</param>
    /// <param name="approvedKey">Where Task Manager records disabled startup apps; changed only by tests.</param>
    public StartAtLogin(
        string executable, string runKey = DefaultRunKey, string approvedKey = DefaultApprovedKey,
        string valueName = "Oravo")
    {
        Command = $"\"{executable}\"";
        _runKey = runKey;
        _approvedKey = approvedKey;
        _valueName = valueName;
    }

    /// <summary>The command Windows runs at login.</summary>
    public string Command { get; }

    /// <summary>
    /// True if Windows will start this executable at login: it is registered (not some other copy)
    /// and has not been switched off in Task Manager.
    /// </summary>
    public bool IsEnabled
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var run = Registry.CurrentUser.OpenSubKey(_runKey);
            if (run?.GetValue(_valueName) is not string command
                || !command.Equals(Command, StringComparison.OrdinalIgnoreCase))
                return false;

            // Task Manager stores a small binary value; an odd first byte means disabled.
            using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey);
            return approved?.GetValue(_valueName) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
        }
    }

    public void Enable()
    {
        if (!OperatingSystem.IsWindows()) return;
        using (var run = Registry.CurrentUser.CreateSubKey(_runKey))
            run.SetValue(_valueName, Command, RegistryValueKind.String);
        ClearTaskManagerState();
    }

    public void Disable()
    {
        if (!OperatingSystem.IsWindows()) return;
        using (var run = Registry.CurrentUser.OpenSubKey(_runKey, writable: true))
            run?.DeleteValue(_valueName, throwOnMissingValue: false);
        ClearTaskManagerState();
    }

    private void ClearTaskManagerState()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var approved = Registry.CurrentUser.OpenSubKey(_approvedKey, writable: true);
        approved?.DeleteValue(_valueName, throwOnMissingValue: false);
    }
}
