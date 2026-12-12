using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DiffTTS.SupertonicHost;
using Microsoft.ML.OnnxRuntime;

// Supertonic 3 host, same protocol as difftts-tts-host: one JSON request per stdin line, one JSON response per stdout line.
// Request:  {"id":1,"engine":"supertonic","model":"<dir>","text":"...","voice":"M1","lang":"ja","speed":1.0,"out":"<file>"}
// Response: {"id":1,"ok":true,"sampleRate":44100,"samples":12345} and float32 little-endian samples written to "out".
// Arguments: --runner cpu|cuda|directml, --device <gpu id>, --steps <flow steps, default 8>. A GPU that fails to start falls back to CPU.
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
var runner = ArgValue(args, "--runner") ?? "cpu";
var device = int.Parse(ArgValue(args, "--device") ?? "0", CultureInfo.InvariantCulture);
var steps = int.Parse(ArgValue(args, "--steps") ?? "8", CultureInfo.InvariantCulture);
var pipelines = new Dictionary<string, SupertonicPipeline>(StringComparer.Ordinal);
var protocol = Console.Out;
Console.SetOut(Console.Error);

while (Console.ReadLine() is { } line)
{
    if (string.IsNullOrWhiteSpace(line))
    {
        continue;
    }
    HostRequest? request = null;
    HostResponse response;
    try
    {
        request = JsonSerializer.Deserialize<HostRequest>(line, json) ?? throw new InvalidDataException("Empty request.");
        if (request.Engine == "ping")
        {
            response = new HostResponse(request.Id, true);
        }
        else if (request.Engine == "voices")
        {
            response = new HostResponse(request.Id, true, Voices: [.. Pipeline(request.Model).Voices()]);
        }
        else
        {
            var pipeline = Pipeline(request.Model);
            var voice = request.Voice ?? (pipeline.Voices() is { Count: > 0 } styles ? styles[0] : throw new InvalidDataException($"No voice styles in {request.Model}."));
            var (samples, _) = pipeline.Synthesize(request.Text, request.Lang ?? "en", voice, request.Speed is > 0 ? request.Speed.Value : 1f, steps);
            var bytes = new byte[samples.Length * sizeof(float)];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            File.WriteAllBytes(request.Out!, bytes);
            response = new HostResponse(request.Id, true, SampleRate: pipeline.SampleRate, Samples: samples.Length);
        }
    }
    catch (Exception e)
    {
        response = new HostResponse(request?.Id ?? 0, false, Error: e.Message);
    }
    protocol.WriteLine(JsonSerializer.Serialize(response, json));
    protocol.Flush();
}

foreach (var pipeline in pipelines.Values)
{
    pipeline.Dispose();
}
return 0;

SupertonicPipeline Pipeline(string model)
{
    if (!pipelines.TryGetValue(model, out var pipeline))
    {
        pipeline = Create(model);
        pipelines[model] = pipeline;
    }
    return pipeline;
}

SupertonicPipeline Create(string model)
{
    if (runner != "cpu")
    {
        try
        {
            var created = new SupertonicPipeline(model, () => GpuOptions(runner, device));
            Console.Error.WriteLine($"supertonic-host: {model} on {runner}");
            return created;
        }
        catch (Exception e) when (e is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException or NotSupportedException)
        {
            Console.Error.WriteLine($"supertonic-host: {runner} failed ({e.Message}), falling back to CPU");
        }
    }
    Console.Error.WriteLine($"supertonic-host: {model} on cpu");
    return new SupertonicPipeline(model, () => new SessionOptions());
}

static SessionOptions GpuOptions(string runner, int device)
{
    var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, EnableMemoryPattern = false };
    switch (runner)
    {
#if ONNXRUNTIME_CUDA
        case "cuda":
            using (var cuda = new OrtCUDAProviderOptions())
            {
                // Grow the memory arena only as much as asked, so the DiffSinger process still fits next to this one.
                cuda.UpdateOptions(new Dictionary<string, string> { ["device_id"] = device.ToString(CultureInfo.InvariantCulture), ["arena_extend_strategy"] = "kSameAsRequested" });
                options.AppendExecutionProvider_CUDA(cuda);
            }
            break;
#endif
#if ONNXRUNTIME_DML
        case "directml":
            options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            options.AppendExecutionProvider_DML(device);
            break;
#endif
        default:
            options.Dispose();
            throw new NotSupportedException($"Runner {runner} is not available in this build.");
    }
    options.AppendExecutionProvider_CPU();
    return options;
}

static string? ArgValue(string[] args, string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

internal sealed record HostRequest(int Id, string Engine, string Model, string Text, string? Voice, string? Lang, float? Speed, string? Out);

internal sealed record HostResponse(int Id, bool Ok, int? SampleRate = null, int? Samples = null, string? Error = null, string[]? Voices = null);
