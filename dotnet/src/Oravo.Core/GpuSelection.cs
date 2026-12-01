namespace Oravo.Core;

/// <summary>A graphics adapter. <see cref="Index"/> is the number DirectML knows it by.</summary>
public sealed record GraphicsAdapter(
    int Index, string Name, long DedicatedMemory, bool IsSoftware = false, uint VendorId = 0)
{
    private const uint Nvidia = 0x10DE;

    public bool IsNvidia => VendorId == Nvidia;

    public override string ToString() =>
        $"{Index}: {Name}" + (IsSoftware
            ? " (software, not useful)"
            : $" ({DedicatedMemory / (1024 * 1024):N0} MB dedicated memory)");
}

/// <summary>Chooses the graphics adapter to run the model on.</summary>
public static class GpuSelection
{
    /// <summary>
    /// <paramref name="choice"/> is the "gpu" setting: an adapter number or part of its name. Null
    /// picks automatically: an NVIDIA card if there is one, otherwise the adapter with the most
    /// dedicated memory (which prefers a graphics card over integrated graphics).
    /// </summary>
    /// <exception cref="ConfigException">No adapter matches the choice.</exception>
    public static GraphicsAdapter Resolve(IReadOnlyList<GraphicsAdapter> adapters, string? choice)
    {
        var text = choice?.Trim();
        if (string.IsNullOrEmpty(text)) return Preferred(adapters);

        var found = text.All(char.IsAsciiDigit)
            ? adapters.FirstOrDefault(a => int.TryParse(text, out var index) && a.Index == index)
            : adapters.FirstOrDefault(a => !a.IsSoftware && a.Name.Contains(text, StringComparison.OrdinalIgnoreCase));

        return found ?? throw new ConfigException(
            $"No graphics adapter matches gpu \"{choice}\". Available: " +
            (adapters.Count > 0 ? string.Join("; ", adapters) : "none") + ".");
    }

    private static GraphicsAdapter Preferred(IReadOnlyList<GraphicsAdapter> adapters) =>
        adapters.Where(a => !a.IsSoftware)
            .OrderByDescending(a => a.IsNvidia)
            .ThenByDescending(a => a.DedicatedMemory)
            .ThenBy(a => a.Index)
            .FirstOrDefault()
        // Nothing to choose between (or the list could not be read): leave it to the first adapter.
        ?? adapters.FirstOrDefault()
        ?? new GraphicsAdapter(0, "default adapter", 0);
}
