"""Stage the exact component inventory from the previously validated x64 release."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest().upper()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    source = args.source.resolve(strict=True)
    destination = args.destination.resolve()
    manifest = source / "Manifest.json"
    inventory = json.loads(manifest.read_text(encoding="utf-8-sig"))["files"]
    if source == destination or source in destination.parents or destination.exists():
        raise ValueError("Use a new component destination outside the source tree.")
    for entry in inventory:
        relative = Path(entry["path"])
        item = (source / relative).resolve(strict=True)
        if source not in item.parents or item.stat().st_size != entry["length"] or sha256(item) != entry["sha256"].upper():
            raise ValueError("Component inventory mismatch: " + entry["path"])
    destination.mkdir(parents=True)
    for entry in inventory:
        relative = Path(entry["path"])
        link = destination / relative
        link.parent.mkdir(parents=True, exist_ok=True)
        os.link(source / relative, link)
    shutil.copy2(manifest, destination / manifest.name)
    print(json.dumps({"componentFiles": len(inventory), "manifestSha256": sha256(manifest)}))


if __name__ == "__main__":
    main()
