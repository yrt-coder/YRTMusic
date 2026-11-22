"""Verify video window behavior on a private Windows desktop."""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import uuid


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--expected-sha256")
    parser.add_argument("--video-id", default="M7lc1UVf-VE")
    parser.add_argument("--video-title", default="YouTube embedded player example")
    parser.add_argument("--favorite-library", type=Path, help="Read only the selected YouTube favorite from this library.")
    parser.add_argument("--language", default="en", choices=("en", "zh-CN", "zh-TW"))
    parser.add_argument("--offline", action="store_true", help="Verify app entry points and navigation policy using an isolated copy.")
    args = parser.parse_args()
    if not re.fullmatch(r"[A-Za-z0-9_-]{11}", args.video_id):
        parser.error("A valid YouTube video ID is required.")
    favorite = None
    if args.favorite_library:
        if args.offline:
            parser.error("The saved favorite check requires live playback.")
        with args.favorite_library.open(encoding="utf-8-sig") as stream:
            library = json.load(stream)
        matches = [song for song in library["Songs"] if song.get("Favorite") and
                   song.get("ProviderId") == "youtube" and song.get("SourceId") == args.video_id]
        if len(matches) != 1:
            parser.error("The selected video must match exactly one saved YouTube favorite.")
        favorite = matches[0]

    application, evidence = args.application.resolve(strict=True), args.evidence.resolve()
    before = sha256(application)
    if args.expected_sha256 and args.expected_sha256.upper() != before:
        raise ValueError("Application hash mismatch.")
    evidence.mkdir(parents=True, exist_ok=False)
    runtime = application.parent
    tested = application
    if args.offline:
        runtime = evidence / "Runtime"
        runtime.mkdir()
        tested = runtime / application.name
        shutil.copy2(application, tested)
        shutil.copy2(application.with_suffix(".exe.config"), tested.with_suffix(".exe.config"))
        if sha256(tested) != before:
            raise ValueError("The isolated copy does not match the candidate.")
    test = runtime / ("MvLive-" + uuid.uuid4().hex + ".exe")
    config = test.with_suffix(".exe.config")
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    manifest = Path(__file__).resolve().parents[1] / "src/app.manifest"
    suite = "MusicVideoAcceptance" if args.offline else "MusicVideoLiveAcceptance"
    source = Path(__file__).with_name(suite + ".cs").resolve()
    helper = Path(__file__).with_name("Run-NavigationAcceptance.py")
    spec = importlib.util.spec_from_file_location("desktop_acceptance", helper)
    desktop = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(desktop)
    try:
        subprocess.run([str(compiler), "/nologo", "/target:exe", "/platform:x64", "/utf8output", "/codepage:65001",
                        f"/win32manifest:{manifest}", f"/r:{tested}", f"/out:{test}",
                        "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll", str(source)],
                       check=True)
        shutil.copy2(tested.with_suffix(".exe.config"), config)
        test_arguments = [application.name] if args.offline else [args.video_id, args.language, args.video_title]
        if favorite:
            test_arguments[2:] = [favorite["Title"], favorite["Artist"], favorite["SourcePage"],
                                  str(favorite["DurationSeconds"] or 0)]
        code = desktop.run_on_private_desktop([str(test), str(evidence), before, *test_arguments], runtime, 100)
        if sha256(application) != before or sha256(tested) != before:
            raise ValueError("The application changed during the MV check.")
        print((evidence / (suite + ".json")).read_text(encoding="utf-8"))
        return code
    finally:
        test.unlink(missing_ok=True)
        config.unlink(missing_ok=True)


if __name__ == "__main__":
    raise SystemExit(main())
