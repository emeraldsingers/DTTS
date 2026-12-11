// Ported from OpenUtau: OpenUtau.Core/Api/G2pDictionaryData.cs (MIT, stakira/OpenUtau@ca5096d). See ThirdParty/OpenUtau/LICENSE.txt.
// DiffTTS: patched by tools/port_openutau_g2p.py (pack loading, yaml, onnx session).
namespace OpenUtau.Api {
    /// <summary>
    /// Data class used to deserialize yaml dictionary.
    /// </summary>
    public class G2pDictionaryData {
        public struct SymbolData {
            public string symbol;
            public string type;
        }

        public struct Entry {
            public string grapheme;
            public string[] phonemes;
        }

        public SymbolData[] symbols;
        public Entry[] entries;
    }
}
