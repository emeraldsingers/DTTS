using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Text;
using DiffTTS.Core.Voices;

namespace DiffTTS.Core.Synthesis;

/// <summary>A loaded preset that turns text into audio with DiffSinger-only prosody.</summary>
public sealed class TextToSpeech : IDisposable
{
    public TextToSpeech(VoicePreset preset, string? dependencyDir = null)
    {
        Preset = preset;
        Voice = DsVoice.Load(preset.Models.ToSpec(), dependencyDir);
        G2p = Voice.CreateG2p(preset.G2pProfile is null ? LanguageProfiles.ForLanguage(preset.Language) : LanguageProfiles.ByName(preset.G2pProfile));
    }

    public VoicePreset Preset { get; }
    public DsVoice Voice { get; }
    public DsG2p G2p { get; }
    public int SampleRate => Voice.Synthesizer.SampleRate;

    public IReadOnlyList<PhraseLayout> Layout(string text) => [.. TextSplitter.Split(text).Select(s => PhraseLayout.Build(s, G2p))];

    public TimedPhrase Time(PhraseLayout layout)
    {
        var dur = Voice.Duration ?? throw new InvalidOperationException($"Voice {Preset.Name} has no duration model.");
        return DsOnlyProsody.Time(layout, dur, Preset.Prosody.ToDsOnlySettings(), Preset.Speakers.For(ModelRole.Dur));
    }

    public float[] Render(TimedPhrase timed) => PhraseRenderer.Render(timed, Voice, Preset.Speakers, Preset.Render.ToSettings());

    /// <summary>Renders every sentence and joins them with the preset's sentence pause.</summary>
    public float[] Render(string text, Action<LaidWord>? onUnknownWord = null)
    {
        var gap = new float[(int)(SampleRate * Preset.Prosody.SentencePauseMs / 1000)];
        var audio = new List<float>();
        foreach (var layout in Layout(text))
        {
            foreach (var word in layout.Words.Where(w => w.Rejected.Length > 0 || w.Phonemes.Length == 0))
            {
                onUnknownWord?.Invoke(word);
            }
            if (audio.Count > 0)
            {
                audio.AddRange(gap);
            }
            audio.AddRange(Render(Time(layout)));
        }
        return [.. audio];
    }

    public void Dispose() => Voice.Dispose();
}
