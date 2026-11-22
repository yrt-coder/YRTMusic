"""Refresh exact QA script copies and verify the local review file list."""

import argparse
import hashlib
import json
from pathlib import Path
import shutil


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def inventory(root, path):
    return dict(path=path.relative_to(root).as_posix(), length=path.stat().st_size, sha256=digest(path))


def write_json(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def finish(folder, project, expected):
    folder, project = folder.resolve(strict=True), project.resolve(strict=True)
    if digest(folder / "YRTMusic.exe") != expected.upper():
        raise ValueError("Review application does not match the signed build.")
    source_root = folder / "Info/Source"
    source_map = source_root / "SourceMap.json"
    sources = json.loads(source_map.read_text(encoding="utf-8"))
    for entry in sources["currentProductionInputs"]:
        if inventory(project, project / entry["path"]) != entry or inventory(source_root, source_root / entry["path"]) != entry:
            raise ValueError("Production source changed after packaging: " + entry["path"])

    prior = {row["path"]: row["role"] for row in sources["files"]}
    for path in sorted((project / "qa").iterdir()):
        if path.is_file() and path.suffix.lower() in {".cs", ".ps1", ".py", ".js", ".mjs"}:
            shutil.copy2(path, source_root / "qa" / path.name)
    files = []
    for path in sorted(source_root.rglob("*")):
        if not path.is_file() or path == source_map:
            continue
        row = inventory(source_root, path)
        row["role"] = prior.get(row["path"], "qa-source")
        files.append(row)
    sources["files"] = files
    write_json(source_map, sources)

    manifest = folder / "Info/TrialFiles.json"
    summary = json.loads(manifest.read_text(encoding="utf-8"))
    summary["files"] = [inventory(folder, path) for path in sorted(folder.rglob("*"))
                        if path.is_file() and path != manifest]
    write_json(manifest, summary)
    reread = json.loads(manifest.read_text(encoding="utf-8"))
    for row in reread["files"]:
        path = (folder / row["path"]).resolve(strict=True)
        if not path.is_relative_to(folder) or inventory(folder, path) != row:
            raise ValueError("Trial file verification failed: " + row["path"])
    return {"sourceFiles": len(files), "productionInputs": len(sources["currentProductionInputs"]),
            "verifiedTrialFiles": len(reread["files"]), "applicationSha256": expected.upper()}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--folder", type=Path, required=True)
    parser.add_argument("--project", type=Path, required=True)
    parser.add_argument("--expected", required=True)
    print(json.dumps(finish(**vars(parser.parse_args()))))
