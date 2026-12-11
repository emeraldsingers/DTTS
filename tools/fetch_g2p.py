"""Download OpenUtau G2P packs into the g2p folder.

Usage: python -I tools/fetch_g2p.py [dest_dir]
The packs are MIT-licensed data from stakira/OpenUtau, pinned to one commit.
"""

import sys
import urllib.request
from pathlib import Path

COMMIT = "ca5096d060de7b9824fbe21268f3a96421c05da0"
BASE = f"https://raw.githubusercontent.com/stakira/OpenUtau/{COMMIT}/OpenUtau.Core/G2p/Data/"
PACKS = [
    "g2p-arpabet.zip",
    "g2p-arpabet-plus.zip",
    "g2p-de.zip",
    "g2p-de-marzipan.zip",
    "g2p-es.zip",
    "g2p-fil.zip",
    "g2p-fr.zip",
    "g2p-fr-millefeuille.zip",
    "g2p-it.zip",
    "g2p-ja-mono.zip",
    "g2p-ko.zip",
    "g2p-pt.zip",
    "g2p-ru.zip",
    "g2p-uk.zip",
]


def main(dest):
    dest.mkdir(parents=True, exist_ok=True)
    for name in PACKS:
        target = dest / name
        if target.exists() and target.stat().st_size > 0:
            continue
        with urllib.request.urlopen(BASE + name, timeout=60) as resp:
            target.write_bytes(resp.read())
        print(f"downloaded {name}")
    (dest / "SOURCE.txt").write_text(f"Source: {BASE}\nLicense: MIT (OpenUtau)\n", encoding="utf-8")


if __name__ == "__main__":
    main(Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parent.parent / "g2p")
