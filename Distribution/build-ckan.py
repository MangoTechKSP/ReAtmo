"""Build a CKAN install descriptor from the release ZIP. Requires PyYAML."""
import argparse
import hashlib
import json
from pathlib import Path
import re
from zipfile import ZipFile

import yaml


def descriptor(archive):
    match = re.fullmatch(r"ReAtmo-(\d+\.\d+\.\d+)\.zip", archive.name)
    if not match:
        raise ValueError("Expected a stable ReAtmo-x.y.z.zip")
    metadata = yaml.safe_load(Path(__file__).with_name("ReAtmo.netkan").read_text(encoding="utf-8-sig"))
    source = metadata.pop("$kref")
    if not re.fullmatch(source.split("/asset_match/")[1], archive.name):
        raise ValueError("NetKAN would skip this archive")
    with ZipFile(archive) as package:
        entries = package.namelist()
        if (len(set(entries)) != len(entries) or "GameData/ReAtmo/Plugins/ReAtmo.dll" not in entries
                or any(not e.startswith("GameData/ReAtmo/") or ".." in e.split("/") or "\\" in e for e in entries)
                or package.testzip() is not None):
            raise ValueError("Invalid GameData archive")
        size = sum(i.file_size for i in package.infolist())
    version = match.group(1)
    repo = metadata["resources"]["repository"]
    metadata.update(spec_version="v1.34", version=version,
                    download=f"{repo}/releases/download/{version}/{archive.name}",
                    download_size=archive.stat().st_size, download_content_type="application/zip",
                    download_hash={"sha256": hashlib.sha256(archive.read_bytes()).hexdigest().upper()},
                    install_size=size)
    return metadata


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("zip", type=Path)
    args = parser.parse_args()
    result = descriptor(args.zip)
    output = args.zip.with_suffix(".ckan")
    output.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(output, result["download_hash"]["sha256"])
