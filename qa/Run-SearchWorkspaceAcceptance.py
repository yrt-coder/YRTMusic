"""Run search workspace, playback and actual export checks on a private desktop."""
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
    parser.add_argument("--expected-sha256", required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--live-catalog", action="store_true")
    args = parser.parse_args()
    application = args.application.resolve(strict=True)
    expected = args.expected_sha256.upper()
    if digest(application) != expected:
        parser.error("application SHA-256 differs from --expected-sha256")

    evidence = args.evidence.resolve()
    runtime = evidence / "Runtime"
    runtime.mkdir(parents=True, exist_ok=False)
    data = evidence / "Data"
    helper = Path(__file__).with_name("Run-NavigationAcceptance.py")
    spec = importlib.util.spec_from_file_location("desktop_acceptance", helper)
    desktop = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(desktop)
    desktop.stage_fixture(data, 0)
    settings_path = data / "settings.json"
    settings = json.loads(settings_path.read_text(encoding="utf-8"))
    settings.update({"Language": "zh-CN", "ReadingPoints": 12, "MinimizeOnClose": False})
    desktop.write_json(settings_path, settings)

    tested = runtime / "YRTMusic.exe"
    shutil.copy2(application, tested)
    config = application.with_suffix(".exe.config")
    shutil.copy2(config, tested.with_suffix(".exe.config"))
    # The embedded playback host and the verified converter also serve local fixture tracks.
    shutil.copytree(application.parent / "Components", runtime / "Components", copy_function=os.link)

    source = Path(__file__).with_name("SearchWorkspaceAcceptance.cs").resolve()
    manifest = source.parents[1] / "src/app.manifest"
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    harness = runtime / "SearchWorkspaceAcceptance.exe"
    subprocess.run([
        str(compiler), "/nologo", "/target:winexe", "/platform:x64", "/utf8output", "/codepage:65001",
        f"/win32manifest:{manifest}", f"/r:{tested}", f"/out:{harness}",
        "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll", str(source),
    ], check=True, cwd=runtime)
    shutil.copy2(config, harness.with_suffix(".exe.config"))
    command = [str(harness), str(evidence), expected]
    if args.live_catalog:
        command.append("live")
    exit_code = desktop.run_on_private_desktop(command, runtime, 120 if args.live_catalog else 90)
    if digest(application) != expected or digest(tested) != expected:
        raise ValueError("The executable changed during acceptance.")
    report_path = evidence / "SearchWorkspaceAcceptance.json"
    report = json.loads(report_path.read_text(encoding="utf-8"))
    print(json.dumps({
        "passed": report["passed"], "dpi": report["dpi"], "checks": len(report["checks"]),
        "failures": [check for check in report["checks"] if not check["passed"]],
        "error": report["failure"], "report": str(report_path),
    }, ensure_ascii=True))
    return 0 if exit_code == 0 and report["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
