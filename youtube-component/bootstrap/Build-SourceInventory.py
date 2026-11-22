"""Read source/build metadata; never execute archive members or downloaded code."""
from __future__ import annotations

import json
import re
import struct
import tarfile
import zlib
from pathlib import Path
from urllib.parse import quote

ROOT = Path(__file__).resolve().parent.parent
BUILD_COMMIT = "5031c6f1082414e53688d39e521849905071070d"


def read_carchive_metadata(path: Path) -> dict:
    blob = path.read_bytes()
    position = blob.rfind(b"MEI\x0c\x0b\x0a\x0b\x0e")
    if position < 0 or position + 88 > len(blob):
        raise ValueError("PyInstaller cookie missing")
    _, length, offset, table_length, python_version, library = struct.unpack(
        "!8sIIII64s", blob[position:position + 88]
    )
    start = position + 88 - length
    if start < 0 or offset + table_length > length:
        raise ValueError("CArchive bounds invalid")
    table = blob[start + offset:start + offset + table_length]
    cursor, metadata, native = 0, [], []
    while cursor < len(table):
        entry_length, entry_offset, compressed, expanded, flag, kind = struct.unpack(
            "!iIIIBc", table[cursor:cursor + 18]
        )
        if entry_length < 18 or cursor + entry_length > len(table):
            raise ValueError("Invalid CArchive entry")
        name = table[cursor + 18:cursor + entry_length].rstrip(b"\0").decode("utf-8")
        cursor += entry_length
        if ".dist-info/" in name.replace("\\", "/") and name.endswith(("METADATA", "PKG-INFO")):
            if expanded > 2_000_000 or entry_offset + compressed > offset:
                raise ValueError("Unexpected metadata size or location")
            raw = blob[start + entry_offset:start + entry_offset + compressed]
            raw = zlib.decompress(raw) if flag else raw
            fields = {}
            for line in raw.decode("utf-8", errors="replace").splitlines():
                if line.startswith(("Name: ", "Version: ")):
                    key, value = line.split(": ", 1)
                    fields[key.lower()] = value
            metadata.append({"archivePath": name.replace("\\", "/"), **fields})
        if name.lower().endswith((".dll", ".pyd")):
            native.append(name.replace("\\", "/"))
    return {"pythonLibrary": library.rstrip(b"\0").decode(), "pythonVersionCookie": python_version,
            "metadata": metadata, "nativeMembers": native,
            "method": "Read-only CArchive table and METADATA inspection; no bytecode executed."}


def assignment(text: str, key: str) -> str | None:
    match = re.search(rf"(?m)^{key}=[\"']([^\"']*)[\"']\s*$", text)
    return match.group(1) if match else None


def source_location(repo: str | None, revision: str | None) -> str | None:
    if not repo or not revision:
        return None
    match = re.match(r"https://github\.com/([^/]+/[^/]+?)(?:\.git)?/?$", repo)
    if match and re.fullmatch(r"[A-Za-z0-9._/-]+", revision):
        return f"https://github.com/{match.group(1)}/archive/{quote(revision, safe='')}.tar.gz"
    if any(host in repo for host in ("gitlab.com/", "gitlab.freedesktop.org/", "code.videolan.org/")):
        base = repo.removesuffix(".git").rstrip("/")
        project = base.rsplit("/", 1)[-1]
        return f"{base}/-/archive/{quote(revision, safe='')}/{project}-{quote(revision, safe='')}.tar.gz"
    if ".googlesource.com/" in repo:
        return f"{repo.rstrip('/')}/+archive/{quote(revision, safe='')}.tar.gz"
    if repo == "https://git.savannah.gnu.org/git/libiconv.git":
        # Official smart-HTTP redirect discovered and verified by a bounded
        # normal-TLS git ls-remote. Keep the fixed commit in the revision field.
        return "https://https.git.savannah.gnu.org/git/libiconv.git"
    if repo.startswith("https://svn.code.sf.net/") and revision.isdigit():
        return f"{repo.rstrip('/')}/?p={revision}"
    return repo


def main() -> None:
    archive = ROOT / "source/BtbN-FFmpeg-Builds-5031c6f.tar.gz"
    texts = {}
    with tarfile.open(archive) as source:
        for member in source.getmembers():
            relative = "/".join(member.name.split("/")[1:])
            if member.isfile() and relative.startswith("scripts.d/") and member.size < 1_000_000:
                texts[relative] = source.extractfile(member).read().decode("utf-8", errors="replace")
    scripts = []
    for path, text in sorted(texts.items()):
        if "ffbuild_" not in text:
            continue
        repo = assignment(text, "SCRIPT_REPO")
        revision = assignment(text, "SCRIPT_COMMIT") or assignment(text, "SCRIPT_REV")
        body = re.search(r"(?ms)^ffbuild_depends\(\)\s*\{\s*\n(.*?)^\}", text)
        dependencies = re.findall(r"(?m)^\s*echo\s+([a-z0-9._-]+)\s*$", body.group(1)) if body else []
        configure = re.search(r"(?ms)^ffbuild_configure\(\)\s*\{\s*\n(.*?)^\}", text)
        scripts.append({
            "id": re.sub(r"^\d+-", "", Path(path).name).removesuffix(".sh"),
            "buildScript": path,
            "buildScriptUrl": f"https://github.com/BtbN/FFmpeg-Builds/blob/{BUILD_COMMIT}/{path}",
            "repo": repo, "revision": revision, "sourceUrl": source_location(repo, revision),
            "configureFlags": sorted(set(re.findall(r"--enable-([A-Za-z0-9_-]+)", configure.group(1)))) if configure else [],
            "declaredDependencies": dependencies,
            "dependencyDeclaration": body.group(1).strip() if body else None,
            "retrievalDirections": "Clone repository, check out the exact revision, initialize recursive submodules, and follow the pinned build script. Preserve source patches and dependency lock files.",
            "nestedSourceMechanisms": [mechanism for mechanism, token in (("recursive git submodules", "submodule update"), ("Cargo.lock and cargo vendor", "cargo vendor"), ("Meson subprojects/wraps", "subprojects")) if token in text],
            "versionEvidence": "Exact release build-script snapshot; not an independently extracted library version.",
        })
    configuration = (ROOT / "licenses/ffmpeg-build-information.txt").read_text(encoding="utf-8")
    enabled = sorted(set(re.findall(r"--enable-([A-Za-z0-9_-]+)", configuration)))
    built_in = {"version3", "pthreads", "schannel", "cuda-llvm"}
    mappings = []
    used = set()
    for flag in enabled:
        matches = [s for s in scripts if flag in s["configureFlags"]] if flag not in built_in else []
        used.update(s["buildScript"] for s in matches)
        mappings.append({"flag": f"--enable-{flag}",
                         "classification": "built-in/toolchain feature" if flag in built_in else "external/configured feature",
                         "matches": [s["buildScript"] for s in matches],
                         "status": "mapped-build-script" if matches else ("built-in" if flag in built_in else "unmapped")})
    by_id = {}
    for script in scripts:
        by_id.setdefault(script["id"], []).append(script)
        for directory in Path(script["buildScript"]).parts[1:-1]:
            group = re.sub(r"^\d+-", "", directory)
            by_id.setdefault(group, []).append(script)
    changed = True
    while changed:
        changed = False
        for script in scripts:
            if script["buildScript"] not in used:
                continue
            for dependency in script["declaredDependencies"]:
                for candidate in by_id.get(dependency, []):
                    if candidate["buildScript"] not in used:
                        used.add(candidate["buildScript"])
                        changed = True
    selected = [s for s in scripts if s["buildScript"] in used]
    result = {"schemaVersion": 1, "ffmpegVersion": "n9.0.2-39-g7adfbe40dc-20261031",
              "binaryCommit": "7adfbe40dcde598f93a6963d2f7b22cd75202ccc",
              "buildScriptsCommit": BUILD_COMMIT, "enabledFlagMappings": mappings,
              "selectedBuildScriptsIncludingDeclaredTransitiveDependencies": selected,
              "allBuildScripts": scripts,
              "limits": ["Configured flags prove feature inclusion, not each external library's compiled version.",
                         "Dependency graph records literal declarations; conditional/dynamic shell logic is not executed.",
                         "Source URL availability is not established by constructing a URL."]}
    (ROOT / "source/ffmpeg-source-inventory.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    carchive = read_carchive_metadata(ROOT / "payload/Components/YouTube/yt-dlp.exe")
    (ROOT / "source/yt-dlp-carchive-inventory.json").write_text(json.dumps(carchive, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"enabledFlags": len(enabled), "mapped": sum(bool(m["matches"]) for m in mappings),
                      "unmapped": [m["flag"] for m in mappings if m["status"] == "unmapped"],
                      "selectedScripts": len(selected), "selectedWithSourcePin": sum(bool(s["repo"] and s["revision"]) for s in selected),
                      "selectedMissingPin": [s["buildScript"] for s in selected if not s["repo"] or not s["revision"]],
                      "carchiveMetadata": carchive["metadata"]}, indent=2))


if __name__ == "__main__":
    main()
