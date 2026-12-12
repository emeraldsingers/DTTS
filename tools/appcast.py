"""Writes the appcast of one build of a release (an RSS file in the Sparkle layout, the same one OpenUtau uses).

The release workflow runs it once per archive and uploads appcast.<build>.xml next to the archives. The app reads
https://github.com/<repo>/releases/latest/download/appcast.<build>.xml, compares the version, downloads the archive
and checks its sha256 before installing.
"""

import argparse
import email.utils
import hashlib
import os
import xml.etree.ElementTree as ET

SPARKLE = "http://www.andymatuschak.org/xml-namespaces/sparkle"


def sha256_of(path):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def build_appcast(tag, file_path, build, repo, notes):
    version = tag.removeprefix("v")
    name = os.path.basename(file_path)
    ET.register_namespace("sparkle", SPARKLE)
    rss = ET.Element("rss", {"version": "2.0"})
    channel = ET.SubElement(rss, "channel")
    ET.SubElement(channel, "title").text = "DiffTTS"
    item = ET.SubElement(channel, "item")
    ET.SubElement(item, "title").text = f"DiffTTS {version}"
    ET.SubElement(item, "pubDate").text = email.utils.formatdate(usegmt=True)
    ET.SubElement(item, "link").text = f"https://github.com/{repo}/releases/tag/{tag}"
    if notes:
        ET.SubElement(item, "description").text = notes
    ET.SubElement(
        item,
        "enclosure",
        {
            "url": f"https://github.com/{repo}/releases/download/{tag}/{name}",
            "length": str(os.path.getsize(file_path)),
            "type": "application/octet-stream",
            f"{{{SPARKLE}}}version": version,
            f"{{{SPARKLE}}}os": "windows" if build.startswith("win") else "linux",
            "sha256": sha256_of(file_path),
        },
    )
    ET.indent(rss)
    return ET.ElementTree(rss)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tag", required=True, help="release tag, for example v0.2.0")
    parser.add_argument("--file", required=True, help="the archive of this build")
    parser.add_argument("--build", required=True, help="win-x64, win-x64-cuda or linux-x64")
    parser.add_argument("--repo", required=True, help="owner/name of the GitHub repository")
    parser.add_argument("--notes", default="", help="short release notes")
    parser.add_argument("--out", required=True, help="appcast file to write")
    args = parser.parse_args()
    tree = build_appcast(args.tag, args.file, args.build, args.repo, args.notes)
    tree.write(args.out, encoding="utf-8", xml_declaration=True)


if __name__ == "__main__":
    main()
