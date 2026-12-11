using YamlDotNet.Serialization;

namespace DiffTTS.Core.DiffSinger;

/// <summary>dsconfig.yaml of one DiffSinger model (acoustic, variance, pitch or duration). Keys and defaults follow OpenUtau DiffSingerConfig.cs.</summary>
public sealed class DsConfig
{
    public string Phonemes { get; set; } = "phonemes.txt";
    public string? Languages { get; set; }
    public string? Acoustic { get; set; }
    public string? Vocoder { get; set; }
    public List<string>? Speakers { get; set; }
    public int HiddenSize { get; set; } = 256;
    public bool UseKeyShiftEmbed { get; set; }
    public bool UseSpeedEmbed { get; set; }
    public bool UseEnergyEmbed { get; set; }
    public bool UseBreathinessEmbed { get; set; }
    public bool UseVoicingEmbed { get; set; }
    public bool UseTensionEmbed { get; set; }
    public DsAugmentationArgs? AugmentationArgs { get; set; }
    public bool UseContinuousAcceleration { get; set; }
    public bool UseLangId { get; set; }
    public bool? UseShallowDiffusion { get; set; }
    public bool? UseVariableDepth { get; set; }
    [YamlMember(Alias = "max_depth")]
    public double MaxDepthRaw { get; set; }
    public string? Dur { get; set; }
    public string? DurType { get; set; }
    public string? Linguistic { get; set; }
    public string? Pitch { get; set; }
    public string? Variance { get; set; }
    public bool PredictDur { get; set; } = true;
    public bool PredictEnergy { get; set; } = true;
    public bool PredictBreathiness { get; set; } = true;
    public bool PredictVoicing { get; set; }
    public bool PredictTension { get; set; }
    public bool UseExpr { get; set; }
    public bool UseNoteRest { get; set; }
    public int SampleRate { get; set; } = 44100;
    public int HopSize { get; set; } = 512;
    public int WinSize { get; set; } = 2048;
    public int FftSize { get; set; } = 2048;
    public int NumMelBins { get; set; } = 128;
    public double MelFmin { get; set; } = 40;
    public double MelFmax { get; set; } = 16000;
    public string MelBase { get; set; } = "10";
    public string MelScale { get; set; } = "slaney";

    /// <summary>use_variable_depth wins over the older use_shallow_diffusion key.</summary>
    [YamlIgnore]
    public bool VariableDepth => UseVariableDepth ?? UseShallowDiffusion ?? false;

    [YamlIgnore]
    public double MaxDepth => UseContinuousAcceleration ? MaxDepthRaw : MaxDepthRaw / 1000.0;

    [YamlIgnore]
    public double FrameMs => 1000.0 * HopSize / SampleRate;
}

public sealed class DsAugmentationArgs
{
    public DsRandomPitchShifting? RandomPitchShifting { get; set; }
}

public sealed class DsRandomPitchShifting
{
    public float[]? Range { get; set; }
}

/// <summary>vocoder.yaml. Keys and defaults follow OpenUtau DiffSingerVocoder.cs.</summary>
public sealed class DsVocoderConfig
{
    public const int MaxMelBins = 255;

    public string Name { get; set; } = "vocoder";
    public string Model { get; set; } = "model.onnx";
    public int SampleRate { get; set; } = 44100;
    public int HopSize { get; set; } = 512;
    public int WinSize { get; set; } = 2048;
    public int FftSize { get; set; } = 2048;
    public int NumMelBins { get; set; } = 128;
    public double MelFmin { get; set; } = 40;
    public double MelFmax { get; set; } = 16000;
    public string MelBase { get; set; } = "10";
    public string MelScale { get; set; } = "slaney";
    public bool PitchControllable { get; set; }
}
