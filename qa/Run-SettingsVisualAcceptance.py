"""Compile and run the settings review against an exact Windows trial executable."""

import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess


def digest(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest().upper()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--expected-sha256", required=True)
    args = parser.parse_args()

    application = args.application.resolve(strict=True)
    expected = args.expected_sha256.upper()
    if digest(application) != expected:
        parser.error("application SHA-256 differs from --expected-sha256")
    evidence = args.evidence.resolve()
    runtime = evidence / "Runtime"
    runtime.mkdir(parents=True, exist_ok=False)
    tested = runtime / "YRTMusic.exe"
    shutil.copy2(application, tested)
    config = application.with_suffix(".exe.config")
    shutil.copy2(config, tested.with_suffix(".exe.config"))

    source = Path(__file__).with_name("SettingsVisualAcceptance.cs").resolve()
    manifest = source.parents[1] / "src/app.manifest"
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    harness = runtime / "SettingsVisualAcceptance.exe"
    subprocess.run([
        str(compiler), "/nologo", "/target:winexe", "/platform:x64", "/utf8output", "/codepage:65001",
        f"/win32manifest:{manifest}", f"/r:{tested}", f"/out:{harness}",
        "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll",
        str(source), str(source.with_name("SettingsVisualMotion.cs")),
    ], check=True, cwd=runtime)
    shutil.copy2(config, harness.with_suffix(".exe.config"))
    spec = importlib.util.spec_from_file_location(
        "desktop_acceptance", source.with_name("Run-NavigationAcceptance.py"))
    desktop = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(desktop)
    code = desktop.run_on_private_desktop([str(harness), str(evidence)], runtime, 130)

    report = evidence / "SettingsVisualAcceptance.json"
    result = json.loads(report.read_text(encoding="utf-8-sig"))
    passed = (code == 0 and result["passed"] and
              result["applicationSha256"] == result["applicationSha256After"] == digest(application) == expected)
    print(json.dumps({"passed": passed, "checks": len(result["checks"]), "report": str(report),
                      "screenshots": len(result["screenshots"]), "failures": result["failures"],
                      "error": result["error"]}, ensure_ascii=False))
    return 0 if passed else 1


if __name__ == "__main__":
    raise SystemExit(main())
