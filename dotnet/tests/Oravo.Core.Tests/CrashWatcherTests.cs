using System.Diagnostics;
using System.Text;
using Oravo.Core.Windows;
using Xunit;

namespace Oravo.Core.Tests;

public class CrashWatcherTests
{
    private const int AccessViolation = unchecked((int)0xC0000005);
    private const int UnhandledDotNetError = unchecked((int)0xE0434352);

    [Theory]
    [InlineData(AccessViolation, true)]
    [InlineData(UnhandledDotNetError, true)]
    [InlineData(unchecked((int)0xC0000409), true)] // fail fast
    [InlineData(unchecked((int)0x80000003), true)] // breakpoint with no debugger
    [InlineData(0, false)] // Quit
    [InlineData(1, false)] // a reported error, or "End task"
    [InlineData(unchecked((int)0xC000013A), false)] // Ctrl+C
    [InlineData(-1, false)] // Stop-Process or Process.Kill
    [InlineData(0x40010004, false)] // ended by Windows at sign-out
    public void TellsACrashFromOtherEndings(int exitCode, bool crash) =>
        Assert.Equal(crash, CrashWatcher.IsCrash(exitCode));

    /// <summary>A program that runs for about a second and ends with the given code.</summary>
    private static Process Ending(int exitCode) => Process.Start(new ProcessStartInfo(
        Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c ping -n 2 127.0.0.1 >nul & exit {exitCode}")
    { UseShellExecute = false, CreateNoWindow = true })!;

    private static List<string> Watch(int exitCode, string sent = "")
    {
        using var app = Ending(exitCode);
        var shown = new List<string>();
        CrashWatcher.Run(app.Id, new MemoryStream(Encoding.UTF8.GetBytes(sent)), shown.Add);
        Assert.True(app.HasExited); // it waited
        return shown;
    }

    [Fact]
    public void ShowsTheErrorCodeAfterACrash() =>
        Assert.Contains("Error code 0xC0000005", Assert.Single(Watch(AccessViolation)));

    [Fact]
    public void ShowsTheReasonTheAppSent() =>
        Assert.Contains(
            "InvalidOperationException: it broke",
            Assert.Single(Watch(UnhandledDotNetError, "InvalidOperationException: it broke\n")));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SaysNothingAfterAnOrdinaryEnd(int exitCode) => Assert.Empty(Watch(exitCode));

    [Fact]
    public void ALongReasonIsShortened() =>
        Assert.True(CrashWatcher.Message(AccessViolation, new string('x', 5000)).Length < 600);

    [Fact]
    public void AnAppThatIsAlreadyGoneIsReportedOnlyIfItSentAReason()
    {
        var shown = new List<string>();
        var gone = int.MaxValue - 3; // no such process
        CrashWatcher.Run(gone, new MemoryStream(), shown.Add);
        Assert.Empty(shown);
        CrashWatcher.Run(gone, new MemoryStream("it broke\n"u8.ToArray()), shown.Add);
        Assert.Contains("it broke", Assert.Single(shown));
    }
}
