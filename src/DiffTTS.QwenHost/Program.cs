using System.Text.Json;
using System.Text.Json.Serialization;
using ElBruno.QwenTTS.Pipeline;
using Microsoft.ML.OnnxRuntime;

// Qwen3-TTS host, same protocol as difftts-tts-host: one JSON request per stdin line, one JSON response per stdout line.
// Request:  {"id":1,"engine":"qwen3","model":"<dir>","text":"...","voice":"vivian","lang":"ru","out":"<file>"}
// Response: {"id":1,"ok":true,"sampleRate":24000,"samples":12345} and float32 little-endian samples written to "out".
// Arguments: --runner cpu|cuda|directml, --device <gpu id>. A GPU that fails to start falls back to CPU.
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
var runner = ArgValue(args, "--runner") ?? "cpu";
var device = int.Parse(ArgValue(args, "--device") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
var pipelines = new Dictionary<string, TtsPipeline>(StringComparer.Ordinal);
// The pipeline prints progress to Console.Out; keep stdout for protocol lines only.
var protocol = Console.Out;
Console.SetOut(Console.Error);

while (Console.ReadLine() is { } line)
{
    if (string.IsNullOrWhiteSpace(line))
    {
        continue;
    }
    QwenRequest? request = null;
    QwenResponse response;
    try
    {
        request = JsonSerializer.Deserialize<QwenRequest>(line, json) ?? throw new InvalidDataException("Empty request.");
        if (request.Engine == "ping")
        {
            response = new QwenResponse(request.Id, true);
        }
        else if (request.Engine == "voices")
        {
            response = new QwenResponse(request.Id, true, Voices: [.. Pipeline(request.Model).Speakers.Order(StringComparer.Ordinal)]);
        }
        else
        {
            var pipeline = Pipeline(request.Model);
            var audio = pipeline.SynthesizeToPcmAsync(request.Text, request.Voice ?? pipeline.Speakers.First(), Language(request.Lang)).GetAwaiter().GetResult();
            var bytes = new byte[audio.Samples.Length * sizeof(float)];
            Buffer.BlockCopy(audio.Samples.ToArray(), 0, bytes, 0, bytes.Length);
            File.WriteAllBytes(request.Out!, bytes);
            response = new QwenResponse(request.Id, true, SampleRate: audio.SampleRate, Samples: audio.Samples.Length);
        }
    }
    catch (Exception e)
    {
        response = new QwenResponse(request?.Id ?? 0, false, Error: e.Message);
    }
    protocol.WriteLine(JsonSerializer.Serialize(response, json));
    protocol.Flush();
}

foreach (var pipeline in pipelines.Values)
{
    pipeline.Dispose();
}
return 0;

TtsPipeline Pipeline(string model)
{
    if (!pipelines.TryGetValue(model, out var pipeline))
    {
        var variant = Directory.Exists(model) && File.Exists(Path.Combine(model, "embeddings", "config.json"))
            && File.ReadAllText(Path.Combine(model, "embeddings", "config.json")).Contains("\"hidden_size\": 2048", StringComparison.Ordinal)
            ? QwenModelVariant.Qwen17B : QwenModelVariant.Qwen06B;
        pipeline = Create(model, variant);
        pipelines[model] = pipeline;
    }
    return pipeline;
}

TtsPipeline Create(string model, QwenModelVariant variant)
{
    if (runner != "cpu")
    {
        try
        {
            // The vocoder's Pad node fails on CUDA with this export (the library then retries on CPU); run it on CPU from the start.
            var created = new TtsPipeline(model, () => GpuOptions(runner, device), OrtSessionHelper.CreateCpuOptions, variant);
            Console.Error.WriteLine($"qwen-host: {model} on {runner}");
            return created;
        }
        catch (Exception e) when (e is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException or NotSupportedException)
        {
            Console.Error.WriteLine($"qwen-host: {runner} failed ({e.Message}), falling back to CPU");
        }
    }
    Console.Error.WriteLine($"qwen-host: {model} on cpu");
    return new TtsPipeline(model, OrtSessionHelper.CreateCpuOptions, null, variant);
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
                cuda.UpdateOptions(new Dictionary<string, string> { ["device_id"] = device.ToString(System.Globalization.CultureInfo.InvariantCulture), ["arena_extend_strategy"] = "kSameAsRequested" });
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

// Qwen3-TTS takes language names; DiffTTS uses ISO codes.
static string Language(string? code) => code switch
{
    "ru" => "russian",
    "en" => "english",
    "ja" => "japanese",
    "zh" => "chinese",
    "ko" => "korean",
    "de" => "german",
    "fr" => "french",
    "es" => "spanish",
    "pt" => "portuguese",
    "it" => "italian",
    _ => "auto",
};

static string? ArgValue(string[] args, string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

internal sealed record QwenRequest(int Id, string Engine, string Model, string Text, string? Voice, string? Lang, string? Out);

internal sealed record QwenResponse(int Id, bool Ok, int? SampleRate = null, int? Samples = null, string[]? Voices = null, string? Error = null);
