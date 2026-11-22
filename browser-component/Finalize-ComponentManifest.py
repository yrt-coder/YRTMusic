"""Verify original Microsoft payload and refresh the browser child manifest.

Run again after the application publisher signs YrtBrowserHost.exe. Never signs,
downloads, launches, deletes or rewrites vendor binaries.
"""
import argparse
import hashlib
import json
from pathlib import Path

SOURCE = Path(__file__).resolve().parent


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def sha(path):
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest().upper()


def finalize(component, lock_path=None, vendor_lock_path=None, architecture="x64"):
    component = component.resolve(strict=True)
    lock = load(lock_path or SOURCE / "BrowserComponent.lock.json")
    vendor = load(vendor_lock_path or SOURCE / "VendorFiles.lock.json")
    expected = {row["path"]: row for row in vendor["files"]}
    metadata = {
        "YrtBrowserHost.exe", "SourceRefs.json", "Component.json",
        "Licenses/Runtime-EULA.html", "Licenses/Runtime-EULA.txt", "Licenses/SDK-LICENSE.txt",
        "Licenses/Runtime-Credits.original.html", "Licenses/THIRD_PARTY_NOTICES.html",
    }
    if architecture == "arm64":
        metadata.add("YrtBrowserHost.exe.config")
    if lock.get("architecture", "x64") != architecture:
        raise ValueError("Browser lock and selected architecture differ.")
    actual = set()
    for path in component.rglob("*"):
        if path.is_symlink() or path.is_junction():
            raise ValueError("Component links are not allowed: " + str(path))
        if path.is_file():
            actual.add(path.relative_to(component).as_posix())
    if actual - (set(expected) | metadata) or (set(expected) | metadata) - actual:
        raise ValueError("Unexpected or missing component files: " + repr(actual ^ (set(expected) | metadata)))
    for rel, row in expected.items():
        path = component / rel
        if path.stat().st_size != row["length"] or sha(path) != row["sha256"]:
            raise ValueError("Original Microsoft file changed: " + rel)
    for name in ("Runtime-EULA.html", "Runtime-EULA.txt", "SDK-LICENSE.txt", "Runtime-Credits.original.html", "THIRD_PARTY_NOTICES.html"):
        if sha(component / "Licenses" / name) != sha(SOURCE / "notices" / name):
            raise ValueError("License/notices differ from the captured source: " + name)
    entries = []
    for rel in sorted(actual - {"Component.json"}):
        path = component / rel
        entries.append({"path": rel, "length": path.stat().st_size, "sha256": sha(path)})
    result = {
        "schemaVersion": 1,
        "componentId": "browser",
        "kind": "webview2_fixed_runtime",
        "name": "Microsoft Edge WebView2 Fixed Version Runtime",
        "version": lock["runtimeVersion"],
        "runtimeVersion": lock["runtimeVersion"],
        "sdkVersion": lock["sdkVersion"],
        "hostVersion": "1.4.0.0",
        "architecture": architecture,
        "hostExecutable": "YrtBrowserHost.exe",
        "runtimeDirectory": lock["runtimeDirectory"],
        "installerTermsPath": lock["installerTermsPath"],
        "installedChromeRequired": False,
        "installedWebView2Required": False,
        "normalMode": "Private WebView2 controller with an unshown Windows host; no standalone browser window",
        "vendorFilesModified": False,
        "hashDescription": lock["hashDescription"],
        "runtimeArchiveSha256": lock["runtimeArchiveSha256"],
        "sdkPackageSha256": lock["sdkPackageSha256"],
        "selfHash": "Excluded; the application-level Components manifest must hash this child manifest.",
        "files": entries,
    }
    target = component / "Component.json"
    target.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return {"passed": True, "component": str(component), "filesInventoried": len(entries), "totalBytes": sum(x["length"] for x in entries), "manifestSha256": sha(target), "hostSha256": sha(component / "YrtBrowserHost.exe"), "vendorFilesVerified": len(expected)}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--component", type=Path, required=True)
    parser.add_argument("--lock", type=Path)
    parser.add_argument("--vendor-lock", type=Path)
    parser.add_argument("--architecture", choices=("x64", "x86", "arm64"), default="x64")
    args = parser.parse_args()
    print(json.dumps(finalize(args.component, args.lock, args.vendor_lock, args.architecture), indent=2))
