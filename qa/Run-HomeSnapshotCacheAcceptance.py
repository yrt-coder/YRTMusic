"""Verify cached discovery startup while the bundled website is unavailable."""

import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--expected-sha256", required=True)
    args = parser.parse_args()
    application = args.application.resolve(strict=True)
    evidence = args.evidence.resolve()
    expected = args.expected_sha256.upper()
    if application.name.lower() != "yrtmusic.exe" or digest(application) != expected:
        parser.error("Expected the built YRTMusic.exe matching --expected-sha256.")
    evidence.mkdir(parents=True, exist_ok=False)
    runtime = evidence / "Runtime"
    runtime.mkdir()
    test_binary = runtime / application.name
    config = application.with_suffix(".exe.config")
    shutil.copy2(application, test_binary)
    shutil.copy2(config, test_binary.with_suffix(".exe.config"))
    qa = Path(__file__).resolve().parent
    spec = importlib.util.spec_from_file_location("desktop_acceptance", qa / "Run-NavigationAcceptance.py")
    desktop = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(desktop)
    manifest = qa.parent / "src/app.manifest"
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    harness = runtime / "HomeSnapshotCacheAcceptance.exe"
    subprocess.run([
        str(compiler), "/nologo", "/target:exe", "/platform:x64", "/utf8output", "/codepage:65001",
        f"/win32manifest:{manifest}", f"/r:{test_binary}", f"/out:{harness}",
        "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll",
        str(qa / "HomeSnapshotCacheAcceptance.cs"),
    ], check=True, cwd=runtime)
    shutil.copy2(config, harness.with_suffix(".exe.config"))
    code = desktop.run_on_private_desktop([str(harness), str(evidence), expected], runtime, 30)
    if digest(application) != expected or digest(test_binary) != expected:
        raise ValueError("The application changed during the acceptance run.")
    report_path = evidence / "HomeCacheAcceptance.json"
    report = json.loads(report_path.read_text(encoding="utf-8"))
    print(json.dumps({"passed": report["passed"], "checks": len(report["checks"]),
                      "failure": report["fault"], "report": str(report_path)}, ensure_ascii=False))
    return 0 if code == 0 and report["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
