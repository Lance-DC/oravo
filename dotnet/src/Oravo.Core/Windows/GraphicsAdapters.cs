using System.Runtime.InteropServices;

namespace Oravo.Core.Windows;

/// <summary>
/// Lists graphics adapters through DXGI, in the order DirectML numbers them. Task Manager's "GPU 0",
/// "GPU 1" labels can be in a different order.
/// </summary>
public static class GraphicsAdapters
{
    private const uint SoftwareFlag = 2;

    // Positions of the methods in the COM interfaces' function tables.
    private const int EnumAdapters1Slot = 12; // IDXGIFactory1
    private const int GetDesc1Slot = 10; // IDXGIAdapter1

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1(nint factory, uint index, out nint adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1(nint adapter, out AdapterDesc1 description);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid interfaceId, out nint factory);

    /// <summary>The adapters, or an empty list if they cannot be queried.</summary>
    public static IReadOnlyList<GraphicsAdapter> List()
    {
        var adapters = new List<GraphicsAdapter>();
        if (!OperatingSystem.IsWindows()) return adapters;

        var factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        if (CreateDXGIFactory1(ref factoryId, out var factory) < 0) return adapters;
        try
        {
            var enumerate = Method<EnumAdapters1>(factory, EnumAdapters1Slot);
            // The call fails once the index is past the last adapter.
            for (uint i = 0; enumerate(factory, i, out var adapter) >= 0; i++)
            {
                try
                {
                    if (Method<GetDesc1>(adapter, GetDesc1Slot)(adapter, out var d) >= 0)
                        adapters.Add(new GraphicsAdapter(
                            (int)i, d.Description, (long)d.DedicatedVideoMemory, (d.Flags & SoftwareFlag) != 0,
                            d.VendorId));
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
        }
        finally
        {
            Marshal.Release(factory);
        }

        return adapters;
    }

    private static T Method<T>(nint instance, int slot)
        where T : Delegate
    {
        var table = Marshal.ReadIntPtr(instance);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, slot * IntPtr.Size));
    }
}
