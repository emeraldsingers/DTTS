"""Copy OpenUtau G2P sources into src/DiffTTS.Core/ThirdParty/OpenUtau and patch them.

Usage: python -I tools/port_openutau_g2p.py <OpenUtau checkout> <DiffTTS root>
Re-running overwrites the ported files, so local edits must live in the patch rules below.
"""

import re
import subprocess
import sys
from pathlib import Path

FILES = [
    "OpenUtau.Core/Api/IG2p.cs",
    "OpenUtau.Core/Api/G2pDictionary.cs",
    "OpenUtau.Core/Api/G2pDictionaryData.cs",
    "OpenUtau.Core/Api/G2pFallbacks.cs",
    "OpenUtau.Core/Api/G2pPack.cs",
    "OpenUtau.Core/Api/G2pRemapper.cs",
    "OpenUtau.Core/G2p/ArpabetG2p.cs",
    "OpenUtau.Core/G2p/ArpabetPlusG2p.cs",
    "OpenUtau.Core/G2p/FilipinoG2p.cs",
    "OpenUtau.Core/G2p/FrenchG2p.cs",
    "OpenUtau.Core/G2p/FrenchMillefeuilleG2p.cs",
    "OpenUtau.Core/G2p/GermanG2p.cs",
    "OpenUtau.Core/G2p/GermanMarzipanG2p.cs",
    "OpenUtau.Core/G2p/ItalianG2p.cs",
    "OpenUtau.Core/G2p/KoreanG2p.cs",
    "OpenUtau.Core/G2p/PortugueseG2p.cs",
    "OpenUtau.Core/G2p/RussianG2p.cs",
    "OpenUtau.Core/G2p/SpanishG2p.cs",
    "OpenUtau.Core/G2p/UkrainianG2p.cs",
]


def patch(text):
    # Packs are loaded from the g2p folder next to the executable instead of embedded resources.
    def resource(match):
        name = match.group(1).replace("_", "-")
        return f'DiffTTS.Core.G2p.G2pPackFiles.Read("g2p-{name}.zip")'

    text = re.sub(r"Data\.Resources\.g2p_([a-z_]+)", resource, text)
    text = text.replace("Core.Yaml.DefaultDeserializer", "DiffTTS.Core.Util.Yaml.Deserializer")
    text = text.replace("using OpenUtau.Core.Util;", "using DiffTTS.Core.Util;")
    text = text.replace("new InferenceSession(g2pData)", "DiffTTS.Core.Onnx.OnnxSessions.CreateCpu(g2pData)")
    return text


def main(ou_root, dst_root):
    ou_root = Path(ou_root)
    dst_root = Path(dst_root) / "src/DiffTTS.Core/ThirdParty/OpenUtau"
    commit = subprocess.run(["git", "-C", str(ou_root), "rev-parse", "--short", "HEAD"], capture_output=True, text=True, check=True).stdout.strip()
    for rel in FILES:
        src = ou_root / rel
        dst = dst_root / rel.removeprefix("OpenUtau.Core/")
        dst.parent.mkdir(parents=True, exist_ok=True)
        body = src.read_text(encoding="utf-8-sig")
        header = f"// Ported from OpenUtau: {rel} (MIT, stakira/OpenUtau@{commit}). See ThirdParty/OpenUtau/LICENSE.txt.\n// DiffTTS: patched by tools/port_openutau_g2p.py (pack loading, yaml, onnx session).\n"
        dst.write_text(header + patch(body), encoding="utf-8")
        print(f"ported {rel}")
    (dst_root / "LICENSE.txt").write_text((ou_root / "LICENSE.txt").read_text(encoding="utf-8-sig"), encoding="utf-8")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
