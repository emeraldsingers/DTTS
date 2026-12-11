using DiffTTS.Core.DiffSinger;

namespace DiffTTS.Core.Voices;

/// <summary>How the speaker of one model was chosen.</summary>
public sealed record SpeakerMatch(ModelRole Role, string? Chosen, bool Matched, IReadOnlyList<string> Candidates);

public sealed record SpeakerMatchReport(SpeakerSelection Selection, IReadOnlyList<SpeakerMatch> Models)
{
    /// <summary>Variance or pitch models that fell back to their first speaker; the user should pick one.</summary>
    public IEnumerable<SpeakerMatch> NeedsAttention => Models.Where(m => !m.Matched && m.Role is ModelRole.Variance or ModelRole.Pitch);
}

/// <summary>
/// Picks a speaker for every model from the acoustic speaker: the embed with the same name (folder, case and ".emb" ignored).
/// Variance and pitch without a match fall back to their first speaker and are reported; the duration model falls back silently.
/// </summary>
public static class SpeakerMatcher
{
    public static SpeakerMatchReport Match(PresetModels models, string? acousticSpeaker, SpeakerSelection? overrides = null)
    {
        var results = new List<SpeakerMatch>();
        var acoustic = DsModelFiles.Load(models.Acoustic).Speakers;
        var chosenAcoustic = acousticSpeaker;
        if (acoustic is not null)
        {
            var index = acousticSpeaker is null ? 0 : acoustic.IndexOf(acousticSpeaker);
            if (index < 0)
            {
                throw new ArgumentException($"Speaker \"{acousticSpeaker}\" is not in the acoustic model. Available: {string.Join(", ", acoustic.Names)}.", nameof(acousticSpeaker));
            }
            chosenAcoustic = acoustic.Names[index];
        }
        results.Add(new SpeakerMatch(ModelRole.Acoustic, chosenAcoustic, true, acoustic?.Names ?? []));

        string? MatchOne(ModelRole role, string? configPath, string? forced)
        {
            if (configPath is null)
            {
                return null;
            }
            var table = DsModelFiles.Load(configPath).Speakers;
            if (table is null)
            {
                results.Add(new SpeakerMatch(role, null, true, []));
                return null;
            }
            if (forced is not null)
            {
                var forcedIndex = table.IndexOf(forced);
                if (forcedIndex < 0)
                {
                    throw new ArgumentException($"Speaker \"{forced}\" is not in the {role} model. Available: {string.Join(", ", table.Names)}.", nameof(overrides));
                }
                results.Add(new SpeakerMatch(role, table.Names[forcedIndex], true, table.Names));
                return table.Names[forcedIndex];
            }
            var index = chosenAcoustic is null ? -1 : table.IndexOf(chosenAcoustic);
            var matched = index >= 0;
            var name = table.Names[matched ? index : 0];
            results.Add(new SpeakerMatch(role, name, matched, table.Names));
            return name;
        }

        var selection = new SpeakerSelection(
            chosenAcoustic,
            MatchOne(ModelRole.Variance, models.Variance, overrides?.Variance),
            MatchOne(ModelRole.Pitch, models.Pitch, overrides?.Pitch),
            MatchOne(ModelRole.Dur, models.Dur, overrides?.Dur));
        return new SpeakerMatchReport(selection, results);
    }
}
