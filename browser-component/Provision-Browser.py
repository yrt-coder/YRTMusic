"""Build a new app-local fixed WebView2 component from pinned official archives.

Packager-only utility. The installed application never downloads or installs a
browser. Refuses an existing/nonempty destination and performs no recursive delete.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import subprocess
import urllib.request
import zipfile

SOURCE = Path(__file__).resolve().parent


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def sha(path):
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest().upper()


def archive(path, url, expected, size, downloads, name):
    if path is None:
        downloads.mkdir(parents=True, exist_ok=True)
        path = downloads / name
        if not path.exists():
            with urllib.request.urlopen(url, timeout=90) as response, path.open("xb") as output:
                shutil.copyfileobj(response, output, 1024 * 1024)
    path = path.resolve(strict=True)
    if path.stat().st_size != size or sha(path) != expected:
        raise ValueError("Pinned official archive mismatch: " + str(path))
    return path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--destination", type=Path, required=True, help="New/empty Components/Browser directory")
    parser.add_argument("--runtime-cab", type=Path)
    parser.add_argument("--sdk-package", type=Path)
    parser.add_argument("--lock", type=Path)
    parser.add_argument("--vendor-lock", type=Path)
    parser.add_argument("--architecture", choices=("x64", "x86", "arm64"), default="x64")
    args = parser.parse_args()
    if os.name != "nt":
        raise RuntimeError("Build this Windows component on Windows.")
    destination = args.destination.resolve()
    if destination.exists() and any(destination.iterdir()):
        raise ValueError("Destination must be new or empty; nothing is deleted.")
    if destination == SOURCE or SOURCE.is_relative_to(destination):
        raise ValueError("Destination cannot contain the component source tree.")
    lock = load(args.lock or SOURCE / "BrowserComponent.lock.json")
    cab = archive(args.runtime_cab, lock["runtimeArchiveUrl"], lock["runtimeArchiveSha256"], lock["runtimeArchiveBytes"], SOURCE / "downloads", "Microsoft.WebView2.FixedVersionRuntime." + lock["runtimeVersion"] + "." + args.architecture + ".cab")
    sdk = archive(args.sdk_package, lock["sdkPackageUrl"], lock["sdkPackageSha256"], lock["sdkPackageBytes"], SOURCE / "downloads", "microsoft.web.webview2." + lock["sdkVersion"] + ".nupkg")
    destination.mkdir(parents=True, exist_ok=True)
    runtime_parent = destination / "Runtime"
    runtime_parent.mkdir()
    expanded = subprocess.run([str(Path(os.environ["WINDIR"]) / "System32/expand.exe"), str(cab), "-F:*", str(runtime_parent)], stdout=subprocess.PIPE, stderr=subprocess.PIPE, creationflags=0x08000000)
    if expanded.returncode:
        raise RuntimeError("Fixed runtime extraction failed: " + expanded.stderr.decode(errors="replace"))
    with zipfile.ZipFile(sdk) as package:
        for name, target in (("lib/net462/Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.Core.dll"), ("lib/net462/Microsoft.Web.WebView2.WinForms.dll", "Microsoft.Web.WebView2.WinForms.dll"), ("runtimes/win-" + args.architecture + "/native/WebView2Loader.dll", "WebView2Loader.dll")):
            (destination / target).write_bytes(package.read(name))
    shutil.copytree(SOURCE / "notices", destination / "Licenses")
    shutil.copy2(SOURCE / "ComponentSourceRefs.json", destination / "SourceRefs.json")
    build = subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(SOURCE / "host/Build-Host.ps1"), "-ComponentDirectory", str(destination), "-TargetArchitecture", args.architecture], creationflags=0x08000000)
    if build.returncode:
        raise RuntimeError("Private browser host build failed.")
    # The manifest is generated after the host is present. Its self hash is covered
    # by the application's aggregate manifest; no local private signing key is used.
    (destination / "Component.json").write_text("{}\n", encoding="utf-8")
    import importlib.util
    spec = importlib.util.spec_from_file_location("yrt_browser_manifest", SOURCE / "Finalize-ComponentManifest.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    print(json.dumps(module.finalize(destination, args.lock, args.vendor_lock, args.architecture), indent=2))


if __name__ == "__main__":
    main()
