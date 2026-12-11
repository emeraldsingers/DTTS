namespace DiffTTS.Core.G2p;

/// <summary>G2P per language for one voice, created on first use. Words in languages without a profile fall back to the primary language.</summary>
public sealed class G2pSet
{
    private readonly Func<string, DsG2p> factory;
    private readonly Dictionary<string, DsG2p?> cache = [];

    public G2pSet(string primary, Func<string, DsG2p> factory)
    {
        Primary = primary;
        this.factory = factory;
    }

    public string Primary { get; }

    /// <summary>G2P for a language, or null when the voice or DiffTTS has no G2P for it.</summary>
    public DsG2p? TryFor(string lang)
    {
        if (!cache.TryGetValue(lang, out var g2p))
        {
            try
            {
                g2p = factory(lang);
            }
            catch (Exception e) when (e is NotSupportedException or FileNotFoundException)
            {
                Serilog.Log.Warning("No G2P for language {Lang}: {Message}", lang, e.Message);
                g2p = null;
            }
            cache[lang] = g2p;
        }
        return g2p;
    }

    public DsG2p For(string lang) => TryFor(lang) ?? TryFor(Primary) ?? throw new InvalidOperationException($"No G2P for the primary language {Primary}.");

    public static implicit operator G2pSet(DsG2p g2p) => new(g2p.Profile.LangCode, _ => g2p);
}
