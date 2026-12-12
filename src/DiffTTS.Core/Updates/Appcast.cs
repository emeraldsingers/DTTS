using System.Xml.Linq;

namespace DiffTTS.Core.Updates;

/// <summary>
/// The appcast of one build of a release: a small RSS file in the Sparkle layout that OpenUtau uses, with the archive's address, size and sha256.
/// tools/appcast.py writes it in the release workflow, one file per build (appcast.win-x64.xml, appcast.win-x64-cuda.xml, appcast.linux-x64.xml).
/// </summary>
public static class Appcast
{
    private static readonly XNamespace Sparkle = "http://www.andymatuschak.org/xml-namespaces/sparkle";

    /// <summary>The first item of an appcast, or null when it has none or cannot be read.</summary>
    public static UpdateInfo? Parse(string xml)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
        var item = document.Descendants("item").FirstOrDefault();
        var enclosure = item?.Element("enclosure");
        var version = (string?)enclosure?.Attribute(Sparkle + "version");
        if (item is null || enclosure is null || string.IsNullOrWhiteSpace(version))
        {
            return null;
        }
        _ = long.TryParse((string?)enclosure.Attribute("length"), System.Globalization.CultureInfo.InvariantCulture, out var size);
        var sha = (string?)enclosure.Attribute("sha256");
        return new UpdateInfo(version, (string?)item.Element("link") ?? "", (string?)enclosure.Attribute("url"), (string?)item.Element("description") ?? "", string.IsNullOrWhiteSpace(sha) ? null : sha.ToLowerInvariant(), size);
    }
}
