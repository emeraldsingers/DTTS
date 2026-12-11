// Generated from OpenUtau.Core/DiffSinger/Phonemizers/*.cs (MIT, stakira/OpenUtau@ca5096d) by tools/port_openutau_phonemizers.py. Do not edit.
using OpenUtau.Api;
using OpenUtau.Core.G2p;

namespace DiffTTS.Core.G2p;

public static partial class LanguageProfiles
{
    private static readonly LanguageProfile[] Generated =
    [
        new("DiffSingerARPAPlusEnglishPhonemizer", "en", "dsdict-en.yaml", () => new ArpabetPlusG2p(), ["aa", "ae", "ah", "ao", "aw", "ax", "ay", "eh", "er", "ey", "ih", "iy", "ow", "oy", "uh", "uw"], ["b", "ch", "d", "dh", "dr", "dx", "f", "g", "hh", "jh", "k", "l", "m", "n", "ng", "p", "q", "r", "s", "sh", "t", "th", "tr", "v", "w", "y", "z", "zh"]),
        new("DiffSingerEnglishPhonemizer", "en", "dsdict-en.yaml", () => new ArpabetG2p(), ["aa", "ae", "ah", "ao", "aw", "ay", "eh", "er", "ey", "ih", "iy", "ow", "oy", "uh", "uw"], ["b", "ch", "d", "dh", "f", "g", "hh", "jh", "k", "l", "m", "n", "ng", "p", "r", "s", "sh", "t", "th", "v", "w", "y", "z", "zh"]),
        new("DiffSingerFilipinoPhonemizer", "fil", "dsdict-fil.yaml", () => new FilipinoG2p(), ["a", "e", "i", "o", "u"], ["q", "b", "d", "dy", "f", "g", "H", "hh", "j", "k", "l", "m", "n", "ng", "ny", "p", "dx", "s", "sy", "t", "th", "ch", "v", "w", "z"]),
        new("DiffSingerFrenchMillfeuillePhonemizer", "fr", "dsdict-fr-millefeuille.yaml", () => new FrenchMillefeuilleG2p(), ["ah", "eh", "ae", "ee", "oe", "ih", "oh", "oo", "ou", "uh", "en", "in", "on"], ["y", "w", "f", "k", "p", "s", "sh", "t", "h", "b", "d", "g", "l", "m", "n", "r", "v", "z", "j", "ng", "q", "uy", "vf", "cl"]),
        new("DiffSingerGermanPhonemizer", "de", "dsdict-de.yaml", () => new GermanG2p(), ["aa", "ae", "ah", "ao", "aw", "ax", "ay", "ee", "eh", "er", "ex", "ih", "iy", "oe", "ohh", "ooh", "oy", "ue", "uh", "uw", "yy"], ["b", "cc", "ch", "d", "dh", "f", "g", "hh", "jh", "k", "l", "m", "n", "ng", "p", "pf", "q", "r", "rr", "s", "sh", "t", "th", "ts", "v", "w", "x", "y", "z", "zh"]),
        new("DiffSingerItalianPhonemizer", "it", "dsdict-it.yaml", () => new ItalianG2p(), ["a", "e", "EE", "i", "o", "OO", "u"], ["b", "d", "dz", "dZZ", "f", "g", "j", "JJ", "k", "l", "LL", "m", "n", "nf", "ng", "p", "r", "s", "SS", "t", "ts", "tSS", "v", "w", "z"]),
        new("DiffSingerKoreanG2PPhonemizer", "ko", "dsdict-ko.yaml", () => new KoreanG2p(), ["a", "e", "eo", "eu", "i", "o", "u", "w", "y"], ["K", "L", "M", "N", "NG", "P", "T", "b", "ch", "d", "g", "h", "j", "jj", "k", "kk", "m", "n", "p", "pp", "r", "s", "ss", "t", "tt"]),
        new("DiffSingerPortuguesePhonemizer", "pt", "dsdict-pt.yaml", () => new PortugueseG2p(), ["E", "O", "a", "a~", "e", "e~", "i", "i~", "o", "o~", "u", "u~"], ["J", "L", "R", "S", "X", "Z", "b", "d", "dZ", "f", "g", "j", "j~", "k", "l", "m", "n", "p", "r", "s", "t", "tS", "v", "w", "w~", "z"]),
        new("DiffSingerRussianPhonemizer", "ru", "dsdict-ru.yaml", () => new RussianG2p(), ["a", "aa", "ay", "ee", "i", "ii", "ja", "je", "jo", "ju", "oo", "u", "uj", "uu", "y", "yy"], ["b", "bb", "c", "ch", "d", "dd", "f", "ff", "g", "gg", "h", "hh", "j", "k", "kk", "l", "ll", "m", "mm", "n", "nn", "p", "pp", "r", "rr", "s", "sch", "sh", "ss", "t", "tt", "v", "vv", "z", "zh", "zz"]),
        new("DiffSingerSpanishPhonemizer", "es", "dsdict-es.yaml", () => new SpanishG2p(), ["a", "e", "i", "o", "u"], ["b", "B", "ch", "d", "D", "f", "g", "G", "gn", "I", "k", "l", "ll", "m", "n", "p", "r", "rr", "s", "t", "U", "w", "x", "y", "Y", "z"]),
        new("DiffSingerUkrainianPhonemizer", "uk", "dsdict-uk.yaml", () => new UkrainianG2p(), ["a", "e", "i", "o", "u", "y"], ["b", "bj", "c", "ch", "cj", "d", "dj", "f", "fj", "g", "gh", "ghj", "gj", "h", "hj", "j", "k", "kj", "l", "lj", "m", "mj", "n", "nj", "p", "pj", "r", "rj", "s", "sh", "shj", "sj", "t", "tj", "v", "vj", "z", "zh", "zhj", "zj"]),
    ];
}
