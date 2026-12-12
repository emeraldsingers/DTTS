using DiffTTS.Core.G2p;
using DiffTTS.Core.Util;

namespace DiffTTS.Core.DiffSinger;

/// <summary>Paths of the models that make up one voice. Every model has its own dsconfig.yaml.</summary>
public sealed record DsVoiceSpec
{
    public required string Acoustic { get; init; }
    public string? Variance { get; init; }
    public string? Pitch { get; init; }
    public string? Dur { get; init; }
    public string? Vocoder { get; init; }

    /// <summary>Folder with dsdict*.yaml; defaults to the dur model folder, as in OpenUtau.</summary>
    public string? DictionaryDir { get; init; }

    /// <summary>Reads an OpenUtau DiffSinger singer folder: dsconfig.yaml plus optional dsdur/, dspitch/, dsvariance/, dsvocoder/.</summary>
    public static DsVoiceSpec FromOpenUtauSinger(string singerDir)
    {
        string? Sub(string folder) => PathResolver.Resolve(singerDir, folder + "/dsconfig.yaml");
        return new DsVoiceSpec
        {
            Acoustic = PathResolver.ResolveOrThrow(singerDir, "dsconfig.yaml", "Acoustic dsconfig"),
            Dur = Sub("dsdur"),
            Pitch = Sub("dspitch"),
            Variance = Sub("dsvariance"),
            Vocoder = PathResolver.Resolve(singerDir, "dsvocoder/vocoder.yaml"),
        };
    }
}

/// <summary>A loaded voice: synthesizer plus optional duration and pitch models and the G2P for one language.</summary>
public sealed class DsVoice : IDisposable
{
    private DsVoice(DsVoiceSpec spec, DsSynthesizer synthesizer, DsDuration? duration, DsPitch? pitch)
    {
        Spec = spec;
        Synthesizer = synthesizer;
        Duration = duration;
        Pitch = pitch;
    }

    public DsVoiceSpec Spec { get; }
    public DsSynthesizer Synthesizer { get; }
    public DsDuration? Duration { get; }
    public DsPitch? Pitch { get; }

    public static DsVoice Load(DsVoiceSpec spec, string? dependencyDir = null, string? fallbackVocoder = null)
    {
        var acousticFiles = DsModelFiles.Load(spec.Acoustic);
        var vocoderPath = spec.Vocoder ?? DsVocoder.Locate(acousticFiles, dependencyDir, fallbackVocoder)
            ?? throw new FileNotFoundException($"No vocoder for {spec.Acoustic}: no dsvocoder folder and vocoder \"{acousticFiles.Config.Vocoder}\" was not found in the dependency folder.");
        var variance = spec.Variance is null ? null : new DsVariance(DsModelFiles.Load(spec.Variance));
        var synthesizer = new DsSynthesizer(new DsAcoustic(acousticFiles), new DsVocoder(vocoderPath), variance);
        var duration = spec.Dur is null ? null : new DsDuration(DsModelFiles.Load(spec.Dur));
        var pitch = spec.Pitch is null ? null : new DsPitch(DsModelFiles.Load(spec.Pitch));
        return new DsVoice(spec, synthesizer, duration, pitch);
    }

    /// <summary>G2P whose output is valid for every model of the voice.</summary>
    public DsG2p CreateG2p(LanguageProfile profile)
    {
        var dictModel = Duration?.Files ?? Synthesizer.Acoustic.Files;
        var dir = Spec.DictionaryDir ?? dictModel.Directory;
        // The pitch model is left out: it substitutes phonemes it does not know (DsModelFiles.TokenOrClosest).
        var models = new List<DsModelFiles> { Synthesizer.Acoustic.Files };
        if (Duration is not null) { models.Add(Duration.Files); }
        if (Synthesizer.Variance is not null) { models.Add(Synthesizer.Variance.Files); }
        return new DsG2p(dir, profile, symbol => models.All(m => m.HasPhoneme(symbol)), dictModel.Config.UseLangId);
    }

    public void Dispose()
    {
        Synthesizer.Dispose();
        Duration?.Dispose();
        Pitch?.Dispose();
    }
}
