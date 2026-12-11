using System.Text.Json;
using System.Text.Json.Serialization;
using SherpaOnnx;

// TTS host: one JSON request per stdin line, one JSON response per stdout line.
// Request:  {"id":1,"engine":"sherpa-vits","model":"<dir>","text":"...","speaker":0,"speed":1.0,"out":"<file>"}
// Response: {"id":1,"ok":true,"sampleRate":22050,"samples":12345} and float32 little-endian samples written to "out".
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
var engines = new Dictionary<string, OfflineTts>(StringComparer.Ordinal);
Console.Out.Flush();

while (Console.ReadLine() is { } line)
{
    if (string.IsNullOrWhiteSpace(line))
    {
        continue;
    }
    TtsRequest? request = null;
    TtsResponse response;
    try
    {
        request = JsonSerializer.Deserialize<TtsRequest>(line, json) ?? throw new InvalidDataException("Empty request.");
        if (request.Engine == "ping")
        {
            response = new TtsResponse(request.Id, true);
        }
        else
        {
            var key = request.Engine + "|" + request.Model;
            if (!engines.TryGetValue(key, out var tts))
            {
                tts = new OfflineTts(Config(request));
                engines[key] = tts;
            }
            // OfflineTtsGeneratedAudio has Dispose() but does not implement IDisposable.
            var audio = tts.Generate(request.Text, request.Speed <= 0 ? 1 : request.Speed, request.Speaker);
            try
            {
                var samples = audio.Samples;
                var bytes = new byte[samples.Length * sizeof(float)];
                Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
                File.WriteAllBytes(request.Out, bytes);
                response = new TtsResponse(request.Id, true, SampleRate: audio.SampleRate, Samples: samples.Length);
            }
            finally
            {
                audio.Dispose();
            }
        }
    }
    catch (Exception e)
    {
        response = new TtsResponse(request?.Id ?? 0, false, Error: e.Message);
    }
    Console.WriteLine(JsonSerializer.Serialize(response, json));
    Console.Out.Flush();
}

foreach (var tts in engines.Values)
{
    tts.Dispose();
}
return 0;

static OfflineTtsConfig Config(TtsRequest request)
{
    var dir = request.Model;
    var config = new OfflineTtsConfig();
    config.Model.NumThreads = Math.Max(1, Environment.ProcessorCount / 2);
    config.Model.Provider = "cpu";
    switch (request.Engine)
    {
        case "sherpa-vits":
            var onnx = Directory.GetFiles(dir, "*.onnx");
            if (onnx.Length != 1)
            {
                throw new InvalidDataException($"Expected one .onnx file in {dir}, found {onnx.Length}.");
            }
            config.Model.Vits.Model = onnx[0];
            config.Model.Vits.Tokens = Path.Combine(dir, "tokens.txt");
            var espeak = Path.Combine(dir, "espeak-ng-data");
            if (Directory.Exists(espeak))
            {
                config.Model.Vits.DataDir = espeak;
            }
            var lexicon = Path.Combine(dir, "lexicon.txt");
            if (File.Exists(lexicon))
            {
                config.Model.Vits.Lexicon = lexicon;
            }
            break;
        case "sherpa-kokoro":
            // Kokoro folder from the sherpa-onnx tts-models release: model(.int8).onnx, voices.bin, tokens.txt, lexicon-*.txt, espeak-ng-data, dict, *.fst.
            var model = Directory.GetFiles(dir, "model*.onnx").OrderBy(f => f.Length).FirstOrDefault()
                ?? throw new InvalidDataException($"No model*.onnx in {dir}.");
            config.Model.Kokoro.Model = model;
            config.Model.Kokoro.Voices = Path.Combine(dir, "voices.bin");
            config.Model.Kokoro.Tokens = Path.Combine(dir, "tokens.txt");
            config.Model.Kokoro.Lexicon = string.Join(",", Directory.GetFiles(dir, "lexicon-*.txt").Order(StringComparer.Ordinal));
            if (Directory.Exists(Path.Combine(dir, "espeak-ng-data")))
            {
                config.Model.Kokoro.DataDir = Path.Combine(dir, "espeak-ng-data");
            }
            if (Directory.Exists(Path.Combine(dir, "dict")))
            {
                config.Model.Kokoro.DictDir = Path.Combine(dir, "dict");
            }
            config.RuleFsts = string.Join(",", Directory.GetFiles(dir, "*.fst").Order(StringComparer.Ordinal));
            break;
        default:
            throw new NotSupportedException($"Unknown engine {request.Engine}.");
    }
    return config;
}

internal sealed record TtsRequest(int Id, string Engine, string Model, string Text, int Speaker, float Speed, string Out);

internal sealed record TtsResponse(int Id, bool Ok, int? SampleRate = null, int? Samples = null, string? Error = null);
