"""Run native lyric acceptance on an isolated Windows desktop."""

import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
from statistics import median
import subprocess
from uuid import uuid4


def compare_transitions(before, after):
    geometry = ("dpi", "clientWidth", "clientHeight")
    if not before["passed"] or any(before[key] != after[key] for key in geometry):
        raise ValueError("Baseline must pass with the same window geometry and DPI.")
    if before["applicationSha256"] != before["applicationSha256After"]:
        raise ValueError("Baseline changed during testing.")
    routes = list(dict.fromkeys(attempt["route"] for attempt in before["attempts"]))
    comparisons = {}
    for route in routes:
        left = [attempt for attempt in before["attempts"] if attempt["route"] == route]
        right = [attempt for attempt in after["attempts"] if attempt["route"] == route]
        if len(left) != len(right):
            raise ValueError("Baseline and candidate exercised different counts for " + route)
        def summarize(attempts):
            timings = {}
            for key in ("actionReturnMs", "firstPostedCallbackMs", "firstPagePaintMs",
                        "firstCoverMotionFrameMs", "coverMotionSettledMs",
                        "completelyUncoveredFrameMs", "firstLyricTextPaintMs", "lyricTextReadyMs"):
                completed = [attempt[key] for attempt in attempts if attempt.get(key, -1) >= 0]
                timings[key] = dict(observed=len(completed), median=round(median(completed), 2) if completed else None)
            return dict(
                trials=len(attempts), timingMilliseconds=timings,
                outgoingSnapshots=sum(attempt["outgoingSnapshot"] for attempt in attempts),
                priorLibraryPaints=sum(attempt["paintedLibraryBeforeLyrics"] for attempt in attempts),
            )
        comparisons[route] = {"baseline": summarize(left), "candidate": summarize(right)}
    return {
        "baselineSha256": before["applicationSha256"], "candidateSha256": after["applicationSha256"],
        **{key: after[key] for key in geometry}, "scope": after["scope"], "routes": comparisons,
    }


def make_cover_preview(application, evidence):
    ffmpeg = application.parent / "Components" / "YouTube" / "ffmpeg.exe"
    if not ffmpeg.is_file():
        raise FileNotFoundError("The bundled ffmpeg component is required for the animation preview.")
    frames = evidence / "CoverMotionFrames"
    timestamps = json.loads((frames / "timecodes.json").read_text(encoding="utf-8-sig"))
    images = sorted(frames.glob("frame-*.png"))
    if len(images) != len(timestamps) or len(images) < 5:
        raise ValueError("The native frame sequence does not match its capture timestamps.")
    durations = [.65, *[min(.14, max(.03, (last - first) / 1000))
                         for first, last in zip(timestamps[1:], timestamps[2:])], 1.]
    sequence = []
    for path, duration in zip(images, durations):
        sequence.extend((f"file '{path.name}'", f"duration {duration:.6f}"))
    sequence.append(f"file '{images[-1].name}'")
    listing = frames / "frames.ffconcat"
    listing.write_text("\n".join(sequence) + "\n", encoding="utf-8")
    preview = evidence / "Lyrics-CoverMotion.gif"
    subprocess.run([
        str(ffmpeg), "-hide_banner", "-loglevel", "error", "-f", "concat", "-safe", "1",
        "-i", str(listing),
        "-filter_complex", "[0:v]split[frames][colors];[colors]palettegen[palette];[frames][palette]paletteuse",
        "-loop", "0", str(preview),
    ], check=True, cwd=frames)
    return preview


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--expected-sha256", required=True)
    test = parser.add_mutually_exclusive_group()
    test.add_argument("--transition", action="store_true")
    test.add_argument("--cover-motion", action="store_true")
    test.add_argument("--native-surface", action="store_true")
    parser.add_argument("--baseline-report", type=Path)
    args = parser.parse_args()
    if args.baseline_report and not args.transition:
        parser.error("--baseline-report requires --transition")

    application = args.application.resolve(strict=True)
    evidence = args.evidence.resolve()
    scripts = Path(__file__).resolve().parent
    spec = importlib.util.spec_from_file_location("desktop_acceptance", scripts / "Run-NavigationAcceptance.py")
    desktop = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(desktop)

    digest = args.expected_sha256.upper()
    with application.open("rb") as binary:
        if hashlib.file_digest(binary, "sha256").hexdigest().upper() != digest:
            raise ValueError("Application SHA-256 differs from the expected file.")
    evidence.mkdir(parents=True, exist_ok=False)
    use_transition_harness = args.transition or args.cover_motion or args.native_surface
    test_name = "LyricsTransitionAcceptance" if use_transition_harness else "LyricsDisplayAcceptance"
    sources = [str(scripts / (test_name + ".cs"))]
    if use_transition_harness:
        sources.extend(str(scripts / (name + ".cs")) for name in (
            "LyricsCoverMotionAcceptance", "LyricsNativeSurfaceAcceptance",
        ))
    harness = application.parent / (test_name + "-" + uuid4().hex + ".exe")
    config = harness.with_suffix(".exe.config")
    windows = Path(os.environ["WINDIR"])
    compiler = windows / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    manifest = scripts.parent / "src/app.manifest"
    try:
        subprocess.run([
            str(compiler), "/nologo", "/target:exe", "/platform:x64", "/utf8output", "/codepage:65001",
            f"/win32manifest:{manifest}", f"/r:{application}", f"/out:{harness}",
            "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Core.dll",
            "/r:System.Web.Extensions.dll", *sources,
        ], check=True, cwd=application.parent)
        shutil.copy2(application.with_suffix(".exe.config"), config)
        launch = [str(harness), str(evidence)]
        if args.cover_motion:
            launch.append("--cover-motion")
        elif args.native_surface:
            launch.append("--native-surface")
        code = desktop.run_on_private_desktop(launch, application.parent, 120)
    finally:
        harness.unlink(missing_ok=True)
        config.unlink(missing_ok=True)
    report = evidence / ("LyricsNativeSurfaceAcceptance.json" if args.native_surface else
                         "LyricsCoverMotionAcceptance.json" if args.cover_motion else test_name + ".json")
    if not report.is_file():
        raise RuntimeError(f"No lyric acceptance report, Windows exit code {code}.")
    result = json.loads(report.read_text(encoding="utf-8-sig"))
    passed = (code == 0 and result["passed"] and result["applicationSha256"] == digest
              and result["applicationSha256After"] == digest)
    if passed and args.baseline_report:
        baseline = json.loads(args.baseline_report.read_text(encoding="utf-8-sig"))
        comparison = compare_transitions(baseline, result)
        (evidence / "LyricsTransitionComparison.json").write_text(
            json.dumps(comparison, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    preview = make_cover_preview(application, evidence) if passed and args.cover_motion else None
    print(json.dumps({"passed": passed, "checks": len(result["checks"]),
                      "error": result["error"], "report": str(report),
                      "preview": str(preview) if preview else None}, ensure_ascii=False))
    return 0 if passed else 1


if __name__ == "__main__":
    raise SystemExit(main())
