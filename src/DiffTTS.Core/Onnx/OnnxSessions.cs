using Microsoft.ML.OnnxRuntime;
using Serilog;

namespace DiffTTS.Core.Onnx;

public enum OnnxRunner
{
    Cpu,
    Cuda,
    DirectML,
}

/// <summary>Creates ONNX Runtime sessions on the selected execution provider, falling back to CPU when the GPU provider fails.</summary>
public static class OnnxSessions
{
    private static readonly Lock DmlLock = new();

    public static OnnxRunner Runner { get; set; } = OnnxRunner.Cpu;

    public static int GpuDeviceId { get; set; }

    /// <summary>Runners this build can use. CPU is always available.</summary>
    public static IReadOnlyList<OnnxRunner> AvailableRunners =>
#if ONNXRUNTIME_DML
        [OnnxRunner.Cpu, OnnxRunner.DirectML];
#elif ONNXRUNTIME_CUDA
        [OnnxRunner.Cpu, OnnxRunner.Cuda];
#else
        [OnnxRunner.Cpu];
#endif

    public static InferenceSession Create(string modelPath) => CreateWithFallback(options => new InferenceSession(modelPath, options), modelPath);

    public static InferenceSession Create(byte[] model, string name) => CreateWithFallback(options => new InferenceSession(model, options), name);

    /// <summary>Small helper models (G2P) always run on CPU.</summary>
    public static InferenceSession CreateCpu(byte[] model) => new(model, CpuOptions());

    public static InferenceSession CreateCpu(string modelPath) => new(modelPath, CpuOptions());

    /// <summary>DirectML crashes natively when session creation, Run and disposal overlap, so every DirectML call goes through this lock.</summary>
    public static T Run<T>(Func<T> action)
    {
        if (Runner != OnnxRunner.DirectML)
        {
            return action();
        }
        lock (DmlLock)
        {
            return action();
        }
    }

    private static InferenceSession CreateWithFallback(Func<SessionOptions, InferenceSession> factory, string name)
    {
        if (Runner == OnnxRunner.Cpu)
        {
            return factory(CpuOptions());
        }
        try
        {
            var session = Run(() => factory(GpuOptions()));
            Log.Information("Loaded {Model} on {Runner}", name, Runner);
            return session;
        }
        catch (Exception e) when (e is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException)
        {
            Log.Warning(e, "Failed to create a {Runner} session for {Model}, falling back to CPU", Runner, name);
            return factory(CpuOptions());
        }
    }

    private static SessionOptions CpuOptions() => new() { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };

    private static SessionOptions GpuOptions()
    {
        var options = CpuOptions();
        switch (Runner)
        {
#if ONNXRUNTIME_DML
            case OnnxRunner.DirectML:
                options.EnableMemoryPattern = false;
                options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
                options.AppendExecutionProvider_DML(GpuDeviceId);
                break;
#endif
#if ONNXRUNTIME_CUDA
            case OnnxRunner.Cuda:
                using (var cuda = CudaOptions(GpuDeviceId))
                {
                    options.AppendExecutionProvider_CUDA(cuda);
                }
                break;
#endif
            default:
                throw new NotSupportedException($"Runner {Runner} is not available in this build.");
        }
        return options;
    }

#if ONNXRUNTIME_CUDA

    /// <summary>CUDA options whose memory arena grows only as much as asked (the default doubles), so a TTS host fits on the same GPU.</summary>
    private static OrtCUDAProviderOptions CudaOptions(int device)
    {
        var cuda = new OrtCUDAProviderOptions();
        cuda.UpdateOptions(new Dictionary<string, string>
        {
            ["device_id"] = device.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["arena_extend_strategy"] = "kSameAsRequested",
        });
        return cuda;
    }
#endif
}
