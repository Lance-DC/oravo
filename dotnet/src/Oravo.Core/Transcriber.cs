using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Oravo.Core.Windows;

namespace Oravo.Core;

/// <summary>
/// Local speech recognition with NVIDIA Parakeet TDT through ONNX Runtime. Everything runs on this
/// machine; the model is loaded from disk and no network access is made.
/// </summary>
/// <remarks>
/// Pipeline (same as onnx-asr): nemo128.onnx turns the waveform into 128-band features, the encoder
/// produces frames, and a greedy loop over decoder_joint emits tokens. TDT also predicts how many
/// frames to skip after each step.
/// </remarks>
public sealed class Transcriber : IDisposable
{
    private const int MaxTokensPerStep = 10;
    private const int StateWidth = 640;

    private InferenceSession? _preprocessor;
    private InferenceSession? _encoder;
    private InferenceSession? _decoder;
    private Vocabulary? _vocab;

    public string Model { get; }
    public string? Quantization { get; }
    public string Device { get; }
    public string ModelDir { get; }
    public int SampleRate { get; }

    /// <summary>The "gpu" setting: an adapter number or part of its name; null picks automatically.</summary>
    public string? Gpu { get; }

    /// <summary>The adapter in use, after <see cref="Load"/>; null when running on the CPU.</summary>
    public GraphicsAdapter? Adapter { get; private set; }

    /// <summary>Execution providers in use, after <see cref="Load"/>.</summary>
    public IReadOnlyList<string> Providers { get; private set; } = [];

    /// <summary>
    /// ONNX Runtime, with its telemetry off: the official Windows builds have it on by default. Ask for
    /// it here before anything else uses the library. Anything it records while starting is not
    /// covered.
    /// </summary>
    private static readonly Lazy<OrtEnv> Runtime = new(() =>
    {
        var environment = OrtEnv.Instance();
        environment.DisableTelemetryEvents();
        return environment;
    });

    public Transcriber(
        string model = ModelFiles.DefaultModel,
        string? quantization = "int8",
        string device = "auto",
        string? modelDir = null,
        int sampleRate = WavReader.ModelSampleRate,
        string? gpu = null)
    {
        Gpu = gpu;
        Model = model;
        Quantization = quantization;
        Device = device;
        ModelDir = modelDir ?? ModelFiles.DefaultModelDir(model);
        SampleRate = sampleRate;
    }

    public bool IsLoaded => _decoder is not null;

    /// <summary>
    /// Whether ONNX Runtime pools CPU memory, after <see cref="Load"/>. Off when running on the CPU.
    /// </summary>
    internal bool UsesCpuMemoryArena { get; private set; }

    /// <summary>
    /// Check, without loading anything, that the model is supported and present and that the chosen
    /// device exists. Sets <see cref="Providers"/> and <see cref="Adapter"/>.
    /// </summary>
    public void Check()
    {
        if (!Model.Contains("tdt", StringComparison.Ordinal))
            throw new NotSupportedException(
                $"Model '{Model}' is not supported yet; only the Parakeet TDT models are.");

        var missing = ModelFiles.MissingFiles(ModelDir, Quantization, Model);
        if (missing.Count > 0)
        {
            var download = Quantization == "int8" ? "oravo download" : "oravo download --precision fp32";
            throw new ModelMissingException(
                $"Model not found in {ModelDir} (missing: {string.Join(", ", missing)}). Run `{download}` first.");
        }

        Providers = DeviceSelection.SelectProviders(
            Device, Runtime.Value.GetAvailableProviders(), Quantization);
        Adapter = Providers.Contains(DeviceSelection.DirectMl)
            ? GpuSelection.Resolve(GraphicsAdapters.List(), Gpu)
            : null;
    }

    /// <summary>Verify and load the model from disk.</summary>
    public void Load()
    {
        Check();
        ModelFiles.Verify(Model, Quantization, ModelDir);

        // ONNX Runtime's CPU memory arena keeps what the longest clip so far needed (about 3 GB after
        // a two-minute dictation with the int8 model). Without it memory stays level, at a small cost
        // in speed. The GPU setup is left as it was.
        UsesCpuMemoryArena = Adapter is not null;

        var suffix = Quantization == "int8" ? ".int8" : "";
        _vocab = Vocabulary.Load(Path.Combine(ModelDir, "vocab.txt"));
        _preprocessor = new InferenceSession(Path.Combine(ModelDir, "nemo128.onnx"), CreateOptions(null, UsesCpuMemoryArena));
        _encoder = new InferenceSession(Path.Combine(ModelDir, $"encoder-model{suffix}.onnx"), CreateOptions(Adapter, UsesCpuMemoryArena));
        _decoder = new InferenceSession(Path.Combine(ModelDir, $"decoder_joint-model{suffix}.onnx"), CreateOptions(Adapter, UsesCpuMemoryArena));

        // Warm up so the first real dictation isn't slow.
        Transcribe(new float[SampleRate]);
    }

    /// <param name="adapter">The graphics adapter to run on, or null for the CPU.</param>
    private static SessionOptions CreateOptions(GraphicsAdapter? adapter, bool cpuMemoryArena)
    {
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            EnableCpuMemArena = cpuMemoryArena,
            // Warnings such as "some nodes were assigned to the CPU" are expected and not actionable.
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
        };
        if (adapter is not null)
        {
            // DirectML requirements: no memory pattern optimisation, sequential execution.
            options.EnableMemoryPattern = false;
            options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            options.AppendExecutionProvider_DML(adapter.Index);
        }

        return options;
    }

    /// <summary>Transcribe mono float samples (-1..1) at <see cref="SampleRate"/>.</summary>
    public string Transcribe(float[] samples)
    {
        if (_decoder is null) Load();
        if (samples.Length == 0) return "";

        var n = samples.Length;
        using var pre = _preprocessor!.Run(
        [
            NamedOnnxValue.CreateFromTensor("waveforms", new DenseTensor<float>(samples, [1, n])),
            NamedOnnxValue.CreateFromTensor("waveforms_lens", new DenseTensor<long>(new long[] { n }, [1])),
        ]);
        var features = Output<float>(pre, "features");
        var featureLengths = Output<long>(pre, "features_lens");

        using var enc = _encoder!.Run(
        [
            NamedOnnxValue.CreateFromTensor("audio_signal", features),
            NamedOnnxValue.CreateFromTensor("length", featureLengths),
        ]);
        var encoded = Output<float>(enc, "outputs"); // [1, 1024, T]
        var length = (int)Output<long>(enc, "encoded_lengths")[0];

        return _vocab!.Decode(Decode(encoded, length));
    }

    private static Tensor<T> Output<T>(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results, string name) =>
        results.First(r => r.Name == name).AsTensor<T>();

    /// <summary>Greedy TDT decoding: returns the emitted token ids.</summary>
    private List<int> Decode(Tensor<float> encoded, int length)
    {
        var vocab = _vocab!;
        var depth = encoded.Dimensions[1];
        var frames = encoded.Dimensions[2];
        var data = encoded.ToArray(); // contiguous [1, depth, frames]
        var frame = new float[depth];
        var state1 = new float[2 * StateWidth];
        var state2 = new float[2 * StateWidth];
        var tokens = new List<int>();

        int t = 0, emitted = 0;
        while (t < length)
        {
            for (var k = 0; k < depth; k++) frame[k] = data[k * frames + t];
            var previous = tokens.Count > 0 ? tokens[^1] : vocab.BlankId;

            using var step = _decoder!.Run(
            [
                NamedOnnxValue.CreateFromTensor("encoder_outputs", new DenseTensor<float>(frame, [1, depth, 1])),
                NamedOnnxValue.CreateFromTensor("targets", new DenseTensor<int>(new[] { previous }, [1, 1])),
                NamedOnnxValue.CreateFromTensor("target_length", new DenseTensor<int>(new[] { 1 }, [1])),
                NamedOnnxValue.CreateFromTensor("input_states_1", new DenseTensor<float>(state1, [2, 1, StateWidth])),
                NamedOnnxValue.CreateFromTensor("input_states_2", new DenseTensor<float>(state2, [2, 1, StateWidth])),
            ]);

            var output = Output<float>(step, "outputs").ToArray(); // vocab logits, then duration logits
            var token = ArgMax(output, 0, vocab.Size);
            var skip = ArgMax(output, vocab.Size, output.Length - vocab.Size);

            if (token != vocab.BlankId)
            {
                // The prediction network state only advances when a real token is emitted.
                state1 = Output<float>(step, "output_states_1").ToArray();
                state2 = Output<float>(step, "output_states_2").ToArray();
                tokens.Add(token);
                emitted++;
            }

            if (skip > 0)
            {
                t += skip;
                emitted = 0;
            }
            else if (token == vocab.BlankId || emitted == MaxTokensPerStep)
            {
                t++;
                emitted = 0;
            }
        }

        return tokens;
    }

    private static int ArgMax(float[] values, int start, int count)
    {
        var best = 0;
        var bestValue = float.NegativeInfinity;
        for (var i = 0; i < count; i++)
        {
            if (values[start + i] > bestValue)
            {
                bestValue = values[start + i];
                best = i;
            }
        }

        return best;
    }

    public string TranscribeFile(string path) => Transcribe(AudioFile.Read(path, SampleRate));

    public void Dispose()
    {
        _preprocessor?.Dispose();
        _encoder?.Dispose();
        _decoder?.Dispose();
    }
}
