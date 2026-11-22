"""Exercise the YRT Music notification-area menu on an isolated Windows desktop."""

import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import wave


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", required=True, type=Path)
    parser.add_argument("--evidence", required=True, type=Path)
    parser.add_argument("--expected-sha256")
    parser.add_argument("--theme", default="Light", choices=("Light", "Dark"))
    parser.add_argument("--language", default="zh-CN", choices=("en", "zh-CN", "zh-TW"))
    args = parser.parse_args()

    application = args.application.resolve(strict=True)
    evidence = args.evidence.resolve()
    digest = sha256(application)
    if args.expected_sha256 and digest != args.expected_sha256.upper():
        parser.error("application SHA-256 differs from --expected-sha256")
    evidence.mkdir(parents=True, exist_ok=False)

    helper = Path(__file__).with_name("Run-NavigationAcceptance.py")
    spec = importlib.util.spec_from_file_location("desktop_acceptance", helper)
    desktop = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(desktop)
    data = evidence / "Data"
    desktop.stage_fixture(data, 0)
    path = data / "settings.json"
    settings = json.loads(path.read_text(encoding="utf-8"))
    settings.update({"Language": args.language, "ThemeMode": args.theme, "MinimizeOnClose": True})
    desktop.write_json(path, settings)
    for name in ("First", "Second"):
        with wave.open(str(data / (name + ".wav")), "wb") as audio:
            audio.setparams((1, 2, 16000, 0, "NONE", "not compressed"))
            audio.writeframes(bytes(36 * 16000 * 2))

    runtime = evidence / "Runtime"
    runtime.mkdir()
    config = application.with_suffix(".exe.config")
    test_app = runtime / application.name
    shutil.copy2(application, test_app)
    shutil.copy2(config, test_app.with_suffix(".exe.config"))
    input_components = application.parent / "Components"
    if input_components.is_dir():
        stage_components = Path(__file__).with_name("Stage-ReviewComponents.py")
        subprocess.run([sys.executable, "-B", str(stage_components), str(input_components),
                        str(runtime / "Components")], check=True)

    source = Path(__file__).with_name("TrayMenuAcceptance.cs").resolve()
    manifest = source.parents[1] / "src" / "app.manifest"
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    harness = runtime / "TrayMenuAcceptance.exe"
    subprocess.run([
        str(compiler), "/nologo", "/target:exe", "/platform:x64", "/utf8output", "/codepage:65001",
        f"/win32manifest:{manifest}", f"/r:{test_app}", f"/out:{harness}",
        "/r:Accessibility.dll", "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll",
        "/r:System.Web.Extensions.dll", str(source),
    ], check=True, cwd=runtime)
    shutil.copy2(config, harness.with_suffix(".exe.config"))
    code = desktop.run_on_private_desktop(
        [str(harness), str(evidence), digest, args.theme, args.language], runtime, 60
    )
    if sha256(application) != digest or sha256(test_app) != digest:
        raise ValueError("An executable changed during the acceptance run.")
    report_path = evidence / "TrayMenuAcceptance.json"
    report = json.loads(report_path.read_text(encoding="utf-8"))
    print(json.dumps({
        "passed": report["passed"], "dpi": report["dpi"], "checks": len(report["checks"]),
        "failures": [row["name"] for row in report["checks"] if not row["passed"]],
        "exception": report["failure"], "report": str(report_path),
    }, ensure_ascii=False))
    return 0 if code == 0 and report["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
