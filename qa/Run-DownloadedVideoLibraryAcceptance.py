"""Exercise the saved-video tab and offline player on a private Windows desktop."""

import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import uuid


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", type=Path, required=True)
    parser.add_argument("--expected-sha256", required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--fixture", type=Path, help="Use an existing local MP4 instead of generating test bars.")
    parser.add_argument("--fixture-title", default="离线播放验证", help="Title shown for the fixture on the native Windows screen.")
    args = parser.parse_args()
    app = args.application.resolve(strict=True)
    expected = args.expected_sha256.upper()
    if digest(app) != expected:
        parser.error("application SHA-256 differs from --expected-sha256")
    evidence = args.evidence.resolve()
    evidence.mkdir(parents=True, exist_ok=False)
    components = app.parent / "Components/YouTube"
    if args.fixture is None:
        fixture = evidence / "local-video-fixture.mp4"
        subprocess.run([str(components / "ffmpeg.exe"), "-hide_banner", "-loglevel", "error", "-f", "lavfi",
                        "-i", "testsrc2=size=400x224:rate=15", "-t", "7", "-c:v", "libopenh264",
                        "-pix_fmt", "yuv420p", "-movflags", "+faststart", str(fixture)], check=True)
    else:
        fixture = args.fixture.resolve(strict=True)
    if fixture.suffix.lower() != ".mp4":
        parser.error("fixture must be an MP4 file")
    probe = subprocess.check_output([str(components / "ffprobe.exe"), "-v", "error", "-show_entries", "format=duration",
                                     "-of", "default=noprint_wrappers=1:nokey=1", str(fixture)], text=True)
    seconds = float(probe.strip())
    if not 6 <= seconds <= 6 * 60 * 60:
        parser.error("fixture must run between six seconds and six hours")
    source = Path(__file__).with_name("DownloadedVideoLibraryAcceptance.cs").resolve()
    manifest = source.parents[1] / "src/app.manifest"
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    harness = app.parent / ("DownloadedVideoLibrary-" + uuid.uuid4().hex + ".exe")
    harness_config = harness.with_suffix(".exe.config")
    helper = source.with_name("Run-NavigationAcceptance.py")
    spec = importlib.util.spec_from_file_location("desktop_acceptance", helper)
    desktop = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(desktop)
    try:
        subprocess.run([str(compiler), "/nologo", "/target:exe", "/platform:x64", "/utf8output", "/codepage:65001",
                        f"/win32manifest:{manifest}", f"/r:{app}", f"/out:{harness}", "/r:System.Windows.Forms.dll",
                        "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll", str(source)], check=True)
        shutil.copy2(app.with_suffix(".exe.config"), harness_config)
        code = desktop.run_on_private_desktop([str(harness), str(evidence), expected, str(fixture),
                                               args.fixture_title, str(seconds)], app.parent, 65)
        report = evidence / "DownloadedVideoLibraryAcceptance.json"
        result = json.loads(report.read_text(encoding="utf-8"))
        passed = code == 0 and result["passed"] and result["applicationSha256"] == digest(app) == expected
        print(json.dumps({"passed": passed, "checks": len(result["checks"]),
                          "failed": [name for name, ok in result["checks"].items() if not ok],
                          "error": result["error"], "report": str(report)}, ensure_ascii=False))
        return 0 if passed else 1
    finally:
        harness.unlink(missing_ok=True)
        harness_config.unlink(missing_ok=True)


if __name__ == "__main__":
    raise SystemExit(main())
