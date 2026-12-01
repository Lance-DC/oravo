namespace Oravo.Core;

/// <summary>Chooses ONNX Runtime execution providers.</summary>
public static class DeviceSelection
{
    public const string Cpu = "CPUExecutionProvider";
    public const string DirectMl = "DmlExecutionProvider";
    private static readonly string[] GpuProviders = ["CUDAExecutionProvider", DirectMl];

    /// <summary>
    /// "auto" uses a GPU provider when the runtime offers one and the model is not int8
    /// (GPU providers lack int8 kernels, which measured slower than the CPU alone).
    /// "gpu" forces a GPU provider and throws if there is none. "cpu" never uses the GPU.
    /// The CPU is always kept as a fallback.
    /// </summary>
    public static IReadOnlyList<string> SelectProviders(
        string device, IReadOnlyCollection<string> available, string? quantization = null)
    {
        if (device is not ("auto" or "cpu" or "gpu"))
            throw new ArgumentException($"Unknown device '{device}'. Choose auto, cpu or gpu.");
        if (device == "cpu") return [Cpu];

        var gpu = GpuProviders.Where(available.Contains).ToList();
        if (device == "gpu" && gpu.Count == 0)
            throw new InvalidOperationException(
                "device is set to 'gpu' but this runtime has no GPU provider " +
                $"(available: {string.Join(", ", available)}).");
        if (device == "auto" && quantization == "int8") return [Cpu];
        return [.. gpu, Cpu];
    }
}
