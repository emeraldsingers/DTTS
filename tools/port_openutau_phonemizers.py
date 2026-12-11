"""Extract DiffSinger G2P language profiles from OpenUtau phonemizer classes into C#.

Usage: python -I tools/port_openutau_phonemizers.py <OpenUtau checkout> <DiffTTS root>
Only classes deriving from DiffSingerG2pPhonemizer with a base G2P are extracted; phonemizers with custom logic are ported by hand.
"""

import re
import subprocess
import sys
from pathlib import Path

CLASS_RE = re.compile(r"class (DiffSinger\w+Phonemizer)\s*:\s*DiffSingerG2pPhonemizer")
DICT_RE = re.compile(r'GetDictionaryName\(\)\s*=>\s*"([^"]+)"')
LANG_RE = re.compile(r'GetLangCode\(\)\s*=>\s*"([^"]+)"')
G2P_RE = re.compile(r"LoadBaseG2p\(\)\s*=>\s*new (\w+)\(\)")
LIST_RE = r"{name}\(\)\s*=>\s*new string\[\]\s*\{{(.*?)\}};"


def strings(block):
    return re.findall(r'"([^"]*)"', block)


def extract(path):
    text = path.read_text(encoding="utf-8-sig")
    cls = CLASS_RE.search(text)
    g2p = G2P_RE.search(text)
    if not cls or not g2p:
        return None
    vowels = re.search(LIST_RE.format(name="GetBaseG2pVowels"), text, re.DOTALL)
    consonants = re.search(LIST_RE.format(name="GetBaseG2pConsonants"), text, re.DOTALL)
    return {
        "name": cls.group(1),
        "dict": DICT_RE.search(text).group(1),
        "lang": LANG_RE.search(text).group(1),
        "g2p": g2p.group(1),
        "vowels": strings(vowels.group(1)) if vowels else [],
        "consonants": strings(consonants.group(1)) if consonants else [],
    }


def cs_list(items):
    return "[" + ", ".join(f'"{x}"' for x in items) + "]"


def main(ou_root, dst_root):
    ou_root = Path(ou_root)
    src_dir = ou_root / "OpenUtau.Core/DiffSinger/Phonemizers"
    commit = subprocess.run(["git", "-C", str(ou_root), "rev-parse", "--short", "HEAD"], capture_output=True, text=True, check=True).stdout.strip()
    ported = {f.stem for f in (Path(dst_root) / "src/DiffTTS.Core/ThirdParty/OpenUtau/G2p").glob("*.cs")}
    profiles = [p for p in (extract(f) for f in sorted(src_dir.glob("*.cs"))) if p and p["g2p"] in ported]
    lines = [
        f"// Generated from OpenUtau.Core/DiffSinger/Phonemizers/*.cs (MIT, stakira/OpenUtau@{commit}) by tools/port_openutau_phonemizers.py. Do not edit.",
        "using OpenUtau.Api;",
        "using OpenUtau.Core.G2p;",
        "",
        "namespace DiffTTS.Core.G2p;",
        "",
        "public static partial class LanguageProfiles",
        "{",
        "    private static readonly LanguageProfile[] Generated =",
        "    [",
    ]
    for p in profiles:
        lines.append(f'        new("{p["name"]}", "{p["lang"]}", "{p["dict"]}", () => new {p["g2p"]}(), {cs_list(p["vowels"])}, {cs_list(p["consonants"])}),')
    lines += ["    ];", "}", ""]
    out = Path(dst_root) / "src/DiffTTS.Core/ThirdParty/OpenUtau/DiffSinger/LanguageProfiles.Generated.cs"
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text("\n".join(lines), encoding="utf-8")
    for p in profiles:
        print(p["name"], p["lang"], p["dict"], p["g2p"])


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
