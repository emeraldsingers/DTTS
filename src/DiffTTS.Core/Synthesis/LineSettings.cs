using DiffTTS.Core.Prosody;
using DiffTTS.Core.Text;
using DiffTTS.Core.Voices;

namespace DiffTTS.Core.Synthesis;

/// <summary>Settings of one line of a script: everything the user can change per line on top of the voice preset.</summary>
public sealed record LineSettings
{
    /// <summary>Main language; null guesses it from the text.</summary>
    public string? Language { get; init; }

    /// <summary>Acoustic speaker (voice color, the last part of a subbank suffix); null keeps the preset's.</summary>
    public string? Speaker { get; init; }

    /// <summary>TTS voice that gives rhythm and intonation; null renders with DiffSinger models alone.</summary>
    public TtsVoice? Prosody { get; init; }

    /// <summary>TTS voices picked by hand for single runs of words ("sentence:run" to voice, see <see cref="PresetProsody.RunVoices"/>); they win over the voice chosen automatically.</summary>
    public Dictionary<string, TtsVoice>? RunVoices { get; init; }

    /// <summary>Semitones added to the voice's pitch center.</summary>
    public float PitchShift { get; init; }

    /// <summary>Scale of intonation movement (1 keeps the TTS range).</summary>
    public float Range { get; init; } = 1;

    public double Speed { get; init; } = 1;

    /// <summary>Linear gain of the rendered audio.</summary>
    public float Volume { get; init; } = 1;

    /// <summary>Silence after the line when lines are played or exported together.</summary>
    public double PauseAfterMs { get; init; } = 400;

    /// <summary>Acoustic diffusion steps; null keeps the preset's.</summary>
    public int? Steps { get; init; }

    /// <summary>
    /// The preset to render <paramref name="text"/> with. Words in a language the prosody voice does not speak get the first catalog voice that does.
    /// </summary>
    public VoicePreset Apply(VoicePreset preset, string text, IReadOnlyCollection<string> voiceLanguages, IReadOnlyList<TtsCatalogEntry> catalog)
    {
        var language = Language ?? ScriptLanguage.GuessPrimary(text, voiceLanguages, voiceLanguages.Contains(preset.Language) ? preset.Language : voiceLanguages.FirstOrDefault() ?? preset.Language);
        Dictionary<string, LanguageVoices>? others = null;
        if (Prosody is not null)
        {
            var main = catalog.FirstOrDefault(e => e.Voice == Prosody);
            foreach (var lang in voiceLanguages.Where(l => main is null || !main.Speaks(l)))
            {
                if (TtsCatalog.For(catalog, lang, Prosody) is { } entry && entry.Voice != Prosody)
                {
                    (others ??= [])[lang] = new LanguageVoices(entry.Voice with { Speed = 1 });
                }
            }
        }
        return preset with
        {
            Language = language,
            Speakers = Speaker is null ? preset.Speakers : SpeakerMatcher.Match(preset.Models, Speaker).Selection,
            Prosody = preset.Prosody with
            {
                Rhythm = Prosody,
                Intonation = null,
                Languages = others,
                RunVoices = RunVoices is { Count: > 0 } ? RunVoices.ToDictionary(kv => kv.Key, kv => kv.Value with { Speed = 1 }) : null,
                BaseMidi = preset.Prosody.BaseMidi + PitchShift,
                PitchRange = Range,
                Speed = Speed,
            },
            Render = Steps is { } steps ? preset.Render with { Steps = steps } : preset.Render,
        };
    }
}
