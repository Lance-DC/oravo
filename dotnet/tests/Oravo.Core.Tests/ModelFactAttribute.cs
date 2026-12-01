using Oravo.Core;

namespace Oravo.Core.Tests;

/// <summary>A fact that is skipped when the int8 Parakeet model is not downloaded on this machine.</summary>
public sealed class ModelFactAttribute : FactAttribute
{
    public ModelFactAttribute() => Skip = ModelAvailability.SkipReason();
}

/// <summary>A theory that is skipped when the int8 Parakeet model is not downloaded.</summary>
public sealed class ModelTheoryAttribute : TheoryAttribute
{
    public ModelTheoryAttribute() => Skip = ModelAvailability.SkipReason();
}

/// <summary>A fact that is skipped when this machine has no audio input device (such as CI).</summary>
public sealed class MicrophoneFactAttribute : FactAttribute
{
    public MicrophoneFactAttribute() =>
        Skip = Oravo.Core.Windows.WaveInRecorder.ListDevices().Count == 0 ? "No audio input device on this machine." : null;
}

internal static class ModelAvailability
{
    public static string? SkipReason()
    {
        var dir = ModelFiles.DefaultModelDir(ModelFiles.DefaultModel);
        return ModelFiles.MissingFiles(dir, "int8").Count > 0
            ? $"Parakeet int8 model not found in {dir}; download it first."
            : null;
    }
}
