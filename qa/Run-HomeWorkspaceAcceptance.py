"""Verify the YRT Music Home workspace without using the active Windows desktop."""

import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def load_desktop_runner():
    helper = Path(__file__).with_name("Run-NavigationAcceptance.py")
    spec = importlib.util.spec_from_file_location("desktop_acceptance", helper)
    desktop = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(desktop)
    return desktop


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--expected-sha256")
    parser.add_argument("--live", action="store_true")
    parser.add_argument("--theme", default="Light", choices=("Light", "Dark"))
    parser.add_argument("--language", default="zh-CN", choices=("en", "zh-CN", "zh-TW"))
    args = parser.parse_args()

    application = args.application.resolve(strict=True)
    if application.name.lower() != "yrtmusic.exe":
        parser.error("expected a built YRTMusic.exe")
    evidence = args.evidence.resolve()
    digest = sha256(application)
    if args.expected_sha256 and digest != args.expected_sha256.upper():
        parser.error("application SHA-256 differs from --expected-sha256")

    evidence.mkdir(parents=True, exist_ok=False)
    desktop = load_desktop_runner()
    data = evidence / "Data"
    desktop.stage_fixture(data, 0)
    settings_path = data / "settings.json"
    settings = json.loads(settings_path.read_text(encoding="utf-8"))
    settings.update({"Language": args.language, "ThemeMode": args.theme, "MinimizeOnClose": False})
    desktop.write_json(settings_path, settings)

    runtime = evidence / "Runtime"
    runtime.mkdir()
    config = application.with_suffix(".exe.config")
    test_app = runtime / application.name
    shutil.copy2(application, test_app)
    shutil.copy2(config, test_app.with_suffix(".exe.config"))
    if args.live:
        browser = application.parent / "Components" / "Browser"
        if browser.is_dir():
            shutil.copytree(browser, runtime / "Components" / "Browser")

    source = Path(__file__).with_name("HomeWorkspaceAcceptance.cs").resolve()
    manifest = source.parents[1] / "src" / "app.manifest"
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    harness = runtime / "HomeWorkspaceAcceptance.exe"
    subprocess.run([
        str(compiler), "/nologo", "/target:exe", "/platform:x64", "/utf8output", "/codepage:65001",
        f"/win32manifest:{manifest}", f"/r:{test_app}", f"/out:{harness}",
        "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll", str(source),
    ], check=True, cwd=runtime)
    shutil.copy2(config, harness.with_suffix(".exe.config"))
    mode = "live" if args.live else "fixture"
    code = desktop.run_on_private_desktop(
        [str(harness), str(evidence), digest, mode, args.theme, args.language], runtime, 60
    )
    if sha256(application) != digest or sha256(test_app) != digest:
        raise ValueError("An executable changed during the acceptance run.")
    report_path = evidence / "HomeWorkspaceAcceptance.json"
    if not report_path.is_file():
        raise FileNotFoundError("The Home workspace harness did not produce its report.")
    report = json.loads(report_path.read_text(encoding="utf-8"))
    print(json.dumps({
        "passed": report["passed"],
        "checks": len(report["checks"]),
        "failures": [row["name"] for row in report["checks"] if not row["passed"]],
        "exception": report["failure"],
        "report": str(report_path),
    }, ensure_ascii=False))
    return 0 if code == 0 and report["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
