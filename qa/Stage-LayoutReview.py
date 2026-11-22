"""Project the exact x64 UI trial and a complete, clean source tree."""

import argparse
import hashlib
import json
from pathlib import Path
import shutil


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def checked_path(root, relative):
    path = (root / relative).resolve(strict=True)
    if not path.is_relative_to(root) or not path.is_file():
        raise ValueError("Invalid input path: " + relative)
    return path


def copy_verified(root, destination, rows):
    for row in rows:
        relative = row["path"]
        path = checked_path(root, relative)
        if path.stat().st_size != row["length"] or digest(path) != row["sha256"].upper():
            raise ValueError("Input inventory differs: " + relative)
        output = destination / relative
        output.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(path, output)


def inventory(root, path, **fields):
    return dict(path=path.relative_to(root).as_posix(), length=path.stat().st_size, sha256=digest(path), **fields)


def stage(runtime, prior, project, output, expected_hash):
    runtime, prior, project = (p.resolve(strict=True) for p in (runtime, prior, project))
    output = output.resolve()
    if any(output.is_relative_to(root) or root.is_relative_to(output) for root in (runtime, prior, project)):
        raise ValueError("Choose a separate trial directory.")
    app = checked_path(runtime, "YRTMusic.exe")
    app_hash = digest(app)
    signing = read_json(runtime / "Info/Signing.json")
    if app_hash != expected_hash.upper() or not signing["passed"] or signing["executableSha256"] != app_hash:
        raise ValueError("The signed executable does not match the reviewed trial.")
    output.mkdir(exist_ok=False)
    info = output / "Info"
    info.mkdir()
    code = info / "Source"
    code.mkdir()
    shutil.copy2(app, output / app.name)
    shutil.copy2(runtime / "YRTMusic.exe.config", output / "YRTMusic.exe.config")
    component_root = (runtime / "Components").resolve(strict=True)
    component_output = output / "Components"
    component_manifest = component_root / "Manifest.json"
    copy_verified(component_root, component_output, read_json(component_manifest)["files"])
    shutil.copy2(component_manifest, component_output / component_manifest.name)
    for path in ("Signing.json", "Signing.txt", "Signing.zh-CN.txt", "Signing.zh-TW.txt", "YRT-GPT.cer"):
        shutil.copy2(runtime / "Info" / path, info / path)
    for language in ("en", "zh-CN", "zh-TW"):
        manual = "Manual." + language + ".txt"
        shutil.copy2(project / "release-docs" / manual, info / manual)

    old_source = (prior / "Info/Source").resolve(strict=True)
    old_map = read_json(old_source / "SourceMap.json")
    supporting = [row for row in old_map["files"] if not row["path"].startswith(("src/", "assets/"))
                  and row["path"] not in {"build.ps1", "README.txt"}]
    copy_verified(old_source, code, supporting)
    for area in ("src", "assets"):
        shutil.copytree(project / area, code / area)
    shutil.copy2(project / "build.ps1", code / "build.ps1")
    shutil.copy2(project / "SourceREADME.txt", code / "README.txt")
    for relative in ("installer/InstallerAcceptance.py", "release-docs/Write-Manuals.py", "release-docs/README.txt",
                     "release-docs/Manual.en.txt", "release-docs/Manual.zh-CN.txt", "release-docs/Manual.zh-TW.txt"):
        shutil.copy2(project / relative, code / relative)
    for area, types in (("qa", {".cs", ".ps1", ".py", ".js", ".mjs"}),
                        ("browser-component/host", {".cs", ".ps1", ".txt", ".md"})):
        for source in (project / area).iterdir():
            if source.is_file() and source.suffix.lower() in types:
                (code / area).mkdir(exist_ok=True, parents=True)
                shutil.copy2(source, code / area / source.name)
    for name in ("Finalize-ComponentManifest.py", "BrowserComponent.lock.json", "VendorFiles.lock.json"):
        shutil.copy2(project / "browser-component" / name, code / "browser-component" / name)

    files, inputs = [], []
    for path in sorted(code.rglob("*")):
        if not path.is_file():
            continue
        relative = path.relative_to(code).as_posix()
        row = inventory(code, path)
        if relative == "build.ps1" or relative.startswith(("src/", "assets/")):
            inputs.append(row)
            role = "current-production-input"
        else:
            role = "qa-source" if relative.startswith("qa/") else "support-source-or-instructions"
        files.append(dict(row, role=role))
    write_json(code / "SourceMap.json", {
        "schemaVersion": 1, "editor": "YRT-GPT", "applicationVersion": "1.4.0", "applicationSha256": app_hash,
        "currentProductionInputCount": len(inputs), "currentProductionInputs": inputs, "files": files,
        "use": "Local signed layout trial",
    })
    (output / "README.txt").write_text(
        "YRT音乐 v1.4.0 · Windows x64\n\n"
        "双击本文件夹中的 YRTMusic.exe 打开本地布局试用版。\n"
        "程序在此目录下建立独立的试用数据。源码和构建脚本位于 Info/Source。\n"
        "该试用版未发布到 GitHub，未附第三方签名时间戳。\n",
        encoding="utf-8-sig",
    )
    write_json(info / "TrialFiles.json", {
        "schemaVersion": 1, "editor": "YRT-GPT", "applicationSha256": app_hash,
        "componentManifestSha256": digest(component_manifest), "publicationStatus": "unpublished",
        "files": [inventory(output, path) for path in sorted(output.rglob("*")) if path.is_file()],
    })
    return {"applicationSha256": app_hash, "sourceFiles": len(files), "buildInputs": len(inputs)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("runtime", "prior", "project", "output"):
        parser.add_argument("--" + option, type=Path, required=True)
    parser.add_argument("--expected-hash", required=True)
    print(json.dumps(stage(**vars(parser.parse_args()))))
