"""Verify native Windows taskbar playback integration against an exact x64 build."""

import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
from uuid import uuid4


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--expected-sha256", required=True)
    parser.add_argument("--explorer", action="store_true", help="Probe actual Explorer with a minimized, non-activating fixture.")
    parser.add_argument("--capture-hover", action="store_true", help="Capture the taskbar flyout for the uniquely identified fixture.")
    parser.add_argument("--capture-controls", action="store_true", help="Capture the full 175% flyout and click the taskbar pause and next buttons.")
    parser.add_argument("--probe-dwm-recovery", action="store_true", help="Verify real DWM bitmaps when the playback toolbar is unavailable.")
    args = parser.parse_args()

    application = args.application.resolve(strict=True)
    evidence = args.evidence.resolve()
    expected = args.expected_sha256.upper()
    if digest(application) != expected:
        parser.error("application SHA-256 differs from --expected-sha256")
    source = Path(__file__).with_name("TaskbarPlaybackAcceptance.cs").resolve()
    manifest = source.parents[1] / "src/app.manifest"
    framework = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
    harness = application.parent / ("YrtTaskbarAcceptance-" + uuid4().hex + ".exe")
    config = harness.with_suffix(".exe.config")
    evidence.mkdir(parents=True, exist_ok=False)
    try:
        subprocess.run([
            str(framework / "csc.exe"), "/nologo", "/target:winexe", "/platform:x64", "/utf8output", "/codepage:65001",
            f"/win32manifest:{manifest}", f"/r:{application}", f"/out:{harness}",
            "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll",
            f"/r:{framework / 'WPF/UIAutomationClient.dll'}", f"/r:{framework / 'WPF/UIAutomationTypes.dll'}",
            f"/r:{framework / 'WPF/WindowsBase.dll'}",
            str(source),
        ], check=True, cwd=application.parent)
        shutil.copy2(application.with_suffix(".exe.config"), config)
        launch = [str(harness), str(evidence)]
        if args.explorer or args.capture_hover or args.capture_controls or args.probe_dwm_recovery:
            mode = "--probe-dwm-recovery" if args.probe_dwm_recovery else "--capture-controls" if args.capture_controls else "--capture-hover" if args.capture_hover else "--explorer"
            code = subprocess.run([*launch, mode], cwd=application.parent, timeout=40).returncode
        else:
            spec = importlib.util.spec_from_file_location("desktop_acceptance", source.with_name("Run-NavigationAcceptance.py"))
            desktop = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(desktop)
            code = desktop.run_on_private_desktop(launch, application.parent, 80)
    finally:
        harness.unlink(missing_ok=True)
        config.unlink(missing_ok=True)
    report = evidence / "TaskbarPlaybackAcceptance.json"
    if not report.is_file():
        raise RuntimeError(f"No taskbar acceptance report, Windows exit code {code}.")
    result = json.loads(report.read_text(encoding="utf-8-sig"))
    passed = code == 0 and result["passed"] and result["applicationSha256"] == result["applicationSha256After"] == expected
    print(json.dumps({"passed": passed, "checks": len(result["checks"]), "report": str(report),
                      "explorerMessages": result["explorerMessages"], "taskbarElementFound": result["taskbarElementFound"],
                      "nativeHoverCaptured": result.get("nativeHoverCaptured"), "hoverError": result.get("hoverError"),
                      "actualClicks": result.get("actualClicks"), "fullToolbarVisible": result.get("fullToolbarVisible"),
                      "error": result["error"]}, ensure_ascii=False))
    return 0 if passed else 1


if __name__ == "__main__":
    raise SystemExit(main())
