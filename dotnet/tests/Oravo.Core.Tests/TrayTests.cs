using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Oravo.Core;
using Oravo.Core.Windows;

namespace Oravo.Core.Tests;

public class LogHubTests
{
    [Fact]
    public void SubscribersGetEarlierLinesThenNewOnesUntilDisposed()
    {
        var hub = new LogHub();
        hub.WriteLine("before");
        var seen = new List<string>();
        var subscription = hub.Subscribe(seen.Add);
        hub.Write("part");
        Assert.Equal(["before"], seen); // an unfinished line is held back
        hub.Write('-');
        hub.WriteLine("done");
        hub.Write("two\r\nthree\n".ToCharArray(), 0, 11);
        Assert.Equal(["before", "part-done", "two", "three"], seen);

        subscription.Dispose();
        hub.WriteLine("after");
        Assert.Equal(4, seen.Count);
    }

    [Fact]
    public void KeepsOnlyTheMostRecentLines()
    {
        var hub = new LogHub(capacity: 2);
        foreach (var line in new[] { "a", "b", "c" }) hub.WriteLine(line);
        var seen = new List<string>();
        hub.Subscribe(seen.Add).Dispose();
        Assert.Equal(["b", "c"], seen);
    }

    [Fact]
    public void AlsoWritesToThePassThroughExactlyOnce()
    {
        var through = new StringWriter();
        var hub = new LogHub(through);
        hub.Write('a');
        hub.Write("bc");
        hub.WriteLine("d");
        hub.Write("ef".AsSpan());
        Assert.Equal("abcd" + hub.NewLine + "ef", through.ToString());
    }
}

[SupportedOSPlatform("windows")]
public sealed class StartAtLoginTests : IDisposable
{
    private readonly string _root = $@"Software\OravoTests\{Guid.NewGuid():N}";

    private string RunKey => _root + @"\Run";

    private string ApprovedKey => _root + @"\Approved";

    private StartAtLogin For(string exe) => new(exe, RunKey, ApprovedKey);

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows()) return;
        Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
        using var parent = Registry.CurrentUser.OpenSubKey(@"Software\OravoTests");
        if (parent is { SubKeyCount: 0, ValueCount: 0 })
            Registry.CurrentUser.DeleteSubKey(@"Software\OravoTests", throwOnMissingSubKey: false);
    }

    [Fact]
    public void EnableRegistersTheQuotedPathAndDisableRemovesIt()
    {
        var startup = For(@"C:\Program Files\Oravo\Oravo.exe");
        Assert.False(startup.IsEnabled);
        startup.Disable(); // harmless when nothing is registered

        startup.Enable();
        Assert.True(startup.IsEnabled);
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            Assert.Equal("\"C:\\Program Files\\Oravo\\Oravo.exe\"", key!.GetValue("Oravo"));

        startup.Disable();
        Assert.False(startup.IsEnabled);
    }

    [Fact]
    public void ACopyElsewhereIsNotEnabledAndEnablingItTakesOver()
    {
        For(@"C:\old\Oravo.exe").Enable();
        var moved = For(@"C:\new\Oravo.exe");
        Assert.False(moved.IsEnabled);
        moved.Enable();
        Assert.True(moved.IsEnabled);
        Assert.False(For(@"C:\old\Oravo.exe").IsEnabled);
    }

    [Fact]
    public void DisabledInTaskManagerCountsAsOffUntilEnabledAgain()
    {
        var startup = For(@"C:\Oravo.exe");
        startup.Enable();
        using (var approved = Registry.CurrentUser.CreateSubKey(ApprovedKey))
        {
            approved.SetValue("Oravo", new byte[] { 2, 0, 0, 0 }, RegistryValueKind.Binary);
            Assert.True(startup.IsEnabled);
            approved.SetValue("Oravo", new byte[] { 3, 0, 0, 0 }, RegistryValueKind.Binary);
            Assert.False(startup.IsEnabled);
        }

        startup.Enable();
        Assert.True(startup.IsEnabled);
    }
}

public class TrayTests
{
    [Fact]
    public void OnlyOneInstanceAtATime()
    {
        var name = $@"Local\OravoTest{Guid.NewGuid():N}";
        var first = SingleInstance.TryAcquire(name);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(name));
        first.Dispose();
        using var again = SingleInstance.TryAcquire(name);
        Assert.NotNull(again);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    public void IconIsARedDotInARoundShape(int size)
    {
        var pixels = TrayIconImage.Render(size);
        Assert.Equal(size * size, pixels.Length);
        Assert.Equal(0, pixels[0]); // transparent corner
        Assert.Equal(unchecked((int)0xFFE84040), pixels[size / 2 * size + size / 2]);
    }

    [Fact]
    public void NotifyIconDataHasTheNativeSize() =>
        Assert.Equal(IntPtr.Size == 8 ? 976 : 956, Marshal.SizeOf<TrayIcon.NotifyIconData>());

    [Fact]
    public void RealIconIsAddedUpdatedAndRemoved()
    {
        var messages = new List<string>();
        var icon = new TrayIcon("Oravo test", () => [], messages.Add);
        var thread = new Thread(icon.Run);
        thread.Start();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!icon.IsAdded && DateTime.UtcNow < deadline) Thread.Sleep(10);
        Assert.True(icon.IsAdded);

        icon.SetTooltip(new string('x', 500)); // longer than Windows allows
        Thread.Sleep(100);
        icon.Quit();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        Assert.False(icon.IsAdded);
        Assert.Empty(messages);
    }

    [Fact]
    public void QuitBeforeRunReturnsAtOnce()
    {
        var icon = new TrayIcon("Oravo test", () => []);
        icon.Quit();
        var thread = new Thread(icon.Run);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
    }
}

public class GpuSelectionTests
{
    private static readonly GraphicsAdapter[] Adapters =
    [
        new(0, "Intel(R) UHD Graphics", 128L << 20, VendorId: 0x8086),
        new(1, "NVIDIA GeForce RTX 3060", 6L << 30, VendorId: 0x10DE),
        new(2, "AMD Radeon RX 7900", 20L << 30, VendorId: 0x1002),
        new(3, "Microsoft Basic Render Driver", 0, IsSoftware: true, VendorId: 0x1414),
    ];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void PicksNvidiaByDefaultEvenWhenItIsNotFirstOrLargest(string? choice) =>
        Assert.Equal(1, GpuSelection.Resolve(Adapters, choice).Index);

    [Fact]
    public void WithoutNvidiaPicksTheMostDedicatedMemory()
    {
        Assert.Equal(2, GpuSelection.Resolve([Adapters[0], Adapters[2], Adapters[3]], null).Index);
        Assert.Equal(0, GpuSelection.Resolve([Adapters[0], Adapters[3]], null).Index);
    }

    [Fact]
    public void StillPicksSomethingWhenThereIsNoHardwareAdapterOrNoList()
    {
        Assert.Equal(3, GpuSelection.Resolve([Adapters[3]], null).Index);
        Assert.Equal(0, GpuSelection.Resolve([], null).Index);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData(" 2 ", 2)]
    [InlineData("intel", 0)]
    [InlineData("Radeon", 2)]
    public void AChoiceByNumberOrNameOverridesTheDefault(string choice, int expected) =>
        Assert.Equal(expected, GpuSelection.Resolve(Adapters, choice).Index);

    [Theory]
    [InlineData("4")]
    [InlineData("99999999999999999999")]
    [InlineData("arc")]
    [InlineData("Basic Render")] // the software adapter is not matched by name
    public void UnknownChoiceListsTheAdapters(string choice)
    {
        var error = Assert.Throws<ConfigException>(() => GpuSelection.Resolve(Adapters, choice));
        Assert.Contains("1: NVIDIA GeForce RTX 3060", error.Message);
    }

    [Fact]
    public void GpuSettingIsReadSavedAndOverridden()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("oravo-gpu").FullName, "config.json");
        File.WriteAllText(path, """{"gpu": 1}""");
        Assert.Equal("1", Config.Load(path).Gpu);
        Config.Load(path).Save(path);
        Assert.Contains("\"gpu\": 1", File.ReadAllText(path));

        new Config { Gpu = "NVIDIA" }.Save(path);
        Assert.Equal("NVIDIA", Config.Load(path).Gpu);
        Assert.Null(new Config().Gpu);
        Assert.Equal("2", Config.Load(path).ApplyOverrides(gpu: "2").Gpu);
        Assert.Equal("1", CommandLine.Parse(["--gpu", "1"]).Gpu);
        Assert.Throws<ArgumentException>(() => CommandLine.Parse(["--gpu"]));
    }

    [Fact]
    public void ListsThisMachinesAdaptersNumberedFromZero()
    {
        var adapters = GraphicsAdapters.List();
        Assert.NotEmpty(adapters);
        Assert.Equal(Enumerable.Range(0, adapters.Count), adapters.Select(a => a.Index));
        Assert.All(adapters, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
        Assert.All(adapters, a => Assert.NotEqual(0u, a.VendorId));
    }
}
