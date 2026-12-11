using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace DiffTTS.Core.Onnx;

/// <summary>Collects named inputs for one session and checks them against the model's declared inputs before running.</summary>
public sealed class OnnxFeed(InferenceSession session, string modelName)
{
    private readonly List<NamedOnnxValue> values = [];

    public bool Declares(string name) => session.InputMetadata.ContainsKey(name);

    public OnnxFeed Add<T>(string name, T[] data, params int[] dims)
    {
        values.Add(NamedOnnxValue.CreateFromTensor(name, new DenseTensor<T>(data, dims)));
        return this;
    }

    /// <summary>Adds a one-element input, shaped as a scalar or as [1] depending on what the model declares.</summary>
    public OnnxFeed AddScalar<T>(string name, T value)
    {
        var rank = session.InputMetadata.TryGetValue(name, out var meta) ? meta.Dimensions.Length : 1;
        var tensor = rank == 0 ? new DenseTensor<T>(new T[] { value }, Array.Empty<int>()) : new DenseTensor<T>(new T[] { value }, new[] { 1 });
        values.Add(NamedOnnxValue.CreateFromTensor(name, tensor));
        return this;
    }

    public OnnxFeed Add(NamedOnnxValue value)
    {
        values.Add(value);
        return this;
    }

    /// <summary>Runs the model after checking that the supplied inputs match the declared ones exactly.</summary>
    public IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run()
    {
        var supplied = values.Select(v => v.Name).ToHashSet();
        var declared = session.InputMetadata.Keys.ToHashSet();
        var missing = declared.Except(supplied).ToList();
        var extra = supplied.Except(declared).ToList();
        if (missing.Count > 0 || extra.Count > 0)
        {
            throw new InvalidDataException($"Inputs of {modelName} do not match its dsconfig.yaml. Missing: [{string.Join(", ", missing)}]. Unexpected: [{string.Join(", ", extra)}].");
        }
        return OnnxSessions.Run(() => session.Run(values));
    }
}
