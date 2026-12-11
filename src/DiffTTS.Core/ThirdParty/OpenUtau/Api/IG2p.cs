// Ported from OpenUtau: OpenUtau.Core/Api/IG2p.cs (MIT, stakira/OpenUtau@ca5096d). See ThirdParty/OpenUtau/LICENSE.txt.
// DiffTTS: patched by tools/port_openutau_g2p.py (pack loading, yaml, onnx session).
namespace OpenUtau.Api {
    public interface IG2p {
        bool IsValidSymbol(string symbol);
        bool IsVowel(string symbol);

        /// <summary>
        /// Returns true if the symbol is a semivowel or liquid phoneme, like y, w, l, r in English.
        /// </summary>
        bool IsGlide(string symbol);

        /// <summary>
        /// Produces a list of phonemes from grapheme.
        /// </summary>
        string[] Query(string grapheme);

        /// <summary>
        /// Produces a list of phonemes from hint, removing invalid symbols.
        /// </summary>
        string[] UnpackHint(string hint, char separator = ' ');
    }
}
