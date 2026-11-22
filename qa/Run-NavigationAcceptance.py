"""Run the Windows navigation checks on an isolated copy of a built YRT Music executable."""

import argparse
import ctypes
from ctypes import wintypes
from datetime import datetime, timedelta, timezone
import hashlib
import json
import math
import os
from pathlib import Path
import shutil
from statistics import median
import struct
import subprocess
from uuid import uuid4
import wave


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def stage_fixture(data, tracks):
    data.mkdir()
    write_json(data / "settings.json", {
        "Language": "en", "ReadingPoints": 14, "ThemeMode": "Light", "Volume": 0,
        "CacheDirectory": str(data / "Cache"), "CachePrefetchMode": "Standard loading",
    })
    if not tracks:
        return

    songs, files, playlist_tracks = [], [], []
    media = data / "Media"
    media.mkdir()
    added = datetime(2024, 1, 1, 12, tzinfo=timezone.utc)
    for index in range(1, tracks + 1):
        video_id = f"{index:011d}"
        provider, label, source_id, url = [
            ("youtube", "YouTube", video_id, f"https://www.youtube.com/watch?v={video_id}"),
            ("gequhai", "gequhai", str(index), f"https://www.gequhai.com/play/{index}"),
            ("direct", "Audio link", None, f"https://example.invalid/fixture-{index}.wav"),
        ][(index - 1) % 3]
        source_id = source_id or hashlib.sha256(url.encode("ascii")).hexdigest().upper()
        online = {
            "Key": f"{len(provider)}:{provider}{len(source_id)}:{source_id}",
            "ProviderId": provider, "SourceId": source_id, "SourcePage": url,
            "Title": f"Fixture {label} {index}", "Artist": "Navigation QA", "DurationSeconds": 1,
        }
        songs.append({**online, "Favorite": True, "AddedUtc": added.isoformat(),
                      "LastPlayedUtc": (added + timedelta(seconds=index)).isoformat()})
        playlist_tracks.append(online)

        local_id = f"{index:032x}"
        path = media / f"Fixture Local {index}.wav"
        with wave.open(str(path), "wb") as audio:
            audio.setparams((1, 2, 8000, 800, "NONE", "not compressed"))
            audio.writeframes(bytes(1600))
        local = {
            "Key": f"5:local32:{local_id}", "ProviderId": "local", "SourceId": local_id,
            "Title": f"Fixture Local {index}", "Artist": "Navigation QA", "FilePath": str(path),
            "State": "Completed", "AddedUtc": added.isoformat(),
        }
        songs.append(local)
        files.append({**local, "Id": local_id, "SongKey": local["Key"], "IsImported": True})

    write_json(data / "library.json", {
        "SchemaVersion": 1, "RetentionDays": 30, "Songs": songs, "Files": files,
        "RecycleBin": [], "ImportedHistoryIds": [],
    })
    write_json(data / "playlists.json", {"SchemaVersion": 1, "Playlists": [{
        "Id": "46ef77dbd18c45438bec7879dbc0101a", "Name": "Navigation fixture playlist",
        "IsFavorite": True, "Tracks": playlist_tracks,
    }, {
        "Id": "46ef77dbd18c45438bec7879dbc0101b", "Name": "Second navigation fixture playlist",
        "IsFavorite": False, "Tracks": playlist_tracks,
    }]})
    write_json(data / "search-results.json", [{**item, "State": "Ready"} for item in playlist_tracks])


def summarize(samples):
    def stats(values):
        ordered = sorted(values)
        return {
            "median": round(median(ordered), 3),
            "p95": round(ordered[math.ceil(0.95 * len(ordered)) - 1], 3),
            "max": round(ordered[-1], 3),
        }

    groups = {"all": []}
    for sample in samples:
        if sample["round"]:
            groups["all"].append(sample)
            groups.setdefault(sample["to"], []).append(sample)
    return {
        page: {"n": len(items), **{key: stats(item[key] for item in items) for key in ("clickMs", "readyMs")}}
        for page, items in groups.items() if items
    }


def run_on_private_desktop(arguments, cwd, timeout_seconds):
    class StartupInfo(ctypes.Structure):
        _fields_ = [
            ("size", wintypes.DWORD), ("reserved", wintypes.LPWSTR), ("desktop", wintypes.LPWSTR),
            ("title", wintypes.LPWSTR),
            *[(field, wintypes.DWORD) for field in (
                "x", "y", "x_size", "y_size", "x_count", "y_count", "fill_attribute", "flags"
            )],
            ("show_window", wintypes.WORD), ("reserved_size", wintypes.WORD),
            ("reserved_bytes", ctypes.c_void_p), ("stdin", wintypes.HANDLE), ("stdout", wintypes.HANDLE),
            ("stderr", wintypes.HANDLE),
        ]

    class ProcessInformation(ctypes.Structure):
        _fields_ = [
            ("process", wintypes.HANDLE), ("thread", wintypes.HANDLE),
            ("process_id", wintypes.DWORD), ("thread_id", wintypes.DWORD),
        ]

    user = ctypes.WinDLL("user32", use_last_error=True)
    system = ctypes.WinDLL("kernel32", use_last_error=True)
    user.CreateDesktopW.argtypes = [wintypes.LPCWSTR, wintypes.LPCWSTR, ctypes.c_void_p,
                                    wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p]
    user.CreateDesktopW.restype = wintypes.HANDLE
    user.CloseDesktop.argtypes = [wintypes.HANDLE]
    system.CreateProcessW.argtypes = [
        wintypes.LPCWSTR, wintypes.LPWSTR, ctypes.c_void_p, ctypes.c_void_p, wintypes.BOOL,
        wintypes.DWORD, ctypes.c_void_p, wintypes.LPCWSTR, ctypes.POINTER(StartupInfo),
        ctypes.POINTER(ProcessInformation),
    ]
    system.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
    system.WaitForSingleObject.restype = wintypes.DWORD
    system.TerminateProcess.argtypes = [wintypes.HANDLE, wintypes.UINT]
    system.GetExitCodeProcess.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
    system.CloseHandle.argtypes = [wintypes.HANDLE]

    name = "YRTMusicNavigation" + uuid4().hex
    desktop = user.CreateDesktopW(name, None, None, 0, 0x01ff, None)
    if not desktop:
        raise ctypes.WinError(ctypes.get_last_error())
    startup = StartupInfo(size=ctypes.sizeof(StartupInfo), desktop=name)
    process = ProcessInformation()
    command = ctypes.create_unicode_buffer(subprocess.list2cmdline(arguments))
    try:
        if not system.CreateProcessW(arguments[0], command, None, None, False, 0x08000000, None, str(cwd),
                                     ctypes.byref(startup), ctypes.byref(process)):
            raise ctypes.WinError(ctypes.get_last_error())
        result = system.WaitForSingleObject(process.process, timeout_seconds * 1000)
        if result == 258:
            system.TerminateProcess(process.process, 2)
            system.WaitForSingleObject(process.process, 5000)
            raise subprocess.TimeoutExpired(arguments, timeout_seconds)
        if result != 0:
            raise ctypes.WinError(ctypes.get_last_error())
        exit_code = wintypes.DWORD()
        if not system.GetExitCodeProcess(process.process, ctypes.byref(exit_code)):
            raise ctypes.WinError(ctypes.get_last_error())
        return exit_code.value
    finally:
        if process.thread:
            system.CloseHandle(process.thread)
        if process.process:
            system.CloseHandle(process.process)
        user.CloseDesktop(desktop)


def stage_local_layout(data):
    stage_fixture(data, 0)
    for name, duration, album in [
        ("Aurora", 5, "Fixture Album"),
        ("Estuary", 7, ""),
        ("Ridge", 9, "Downloaded Album"),
    ]:
        path = data / (name + ".wav")
        with wave.open(str(path), "wb") as audio:
            audio.setparams((1, 2, 16000, 16000 * duration, "NONE", "not compressed"))
            audio.writeframes(bytes(32000 * duration))
        if album:
            value = (album + "\0").encode("ascii")
            subchunk = b"IPRD" + struct.pack("<I", len(value)) + value + bytes(len(value) % 2)
            info = b"INFO" + subchunk
            content = path.read_bytes() + b"LIST" + struct.pack("<I", len(info)) + info
            path.write_bytes(content[:4] + struct.pack("<I", len(content) - 8) + content[8:])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--expected-sha256")
    parser.add_argument("--tracks", type=int, default=200, help="rows per populated list and search result")
    parser.add_argument("--rounds", type=int, default=12, help="measured six-click cycles after the first cycle")
    parser.add_argument("--local-layout", action="store_true", help="check the Local & Downloads layout with actual media")
    parser.add_argument("--components", type=Path, help="directory containing the candidate's ffprobe and manifest")
    args = parser.parse_args()
    if os.name != "nt" or not 1 <= args.tracks <= 500 or args.rounds < 1:
        parser.error("requires Windows, 1 to 500 tracks, and at least one round")

    application = args.application.resolve(strict=True)
    config = Path(str(application) + ".config")
    evidence = args.evidence.resolve()
    application_hash = hashlib.sha256(application.read_bytes()).hexdigest().upper()
    if args.expected_sha256 and application_hash != args.expected_sha256.upper():
        parser.error("application hash differs from --expected-sha256")
    evidence.mkdir(parents=True, exist_ok=False)
    staging = evidence / "Runtime"
    staging.mkdir()
    tested_app = staging / "YRTMusic.exe"
    shutil.copy2(application, tested_app)
    shutil.copy2(config, Path(str(tested_app) + ".config"))

    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    harness_name = "LocalLayoutAcceptance" if args.local_layout else "NavigationAcceptance"
    source = Path(__file__).with_name(harness_name + ".cs").resolve()
    manifest = source.parent.parent / "src/app.manifest"
    harness = staging / (harness_name + ".exe")
    subprocess.run([
        str(compiler), "/nologo", "/target:exe", "/platform:x64", "/utf8output", "/codepage:65001",
        f"/win32manifest:{manifest}", f"/r:{tested_app}", f"/out:{harness}",
        "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Core.dll", "/r:System.Web.Extensions.dll",
        str(source),
    ], check=True, cwd=staging)
    shutil.copy2(config, Path(str(harness) + ".config"))

    if args.local_layout:
        components = args.components or (application.parent / "Components/YouTube")
        component_staging = staging / "Components/YouTube"
        component_staging.mkdir(parents=True)
        for name in ("component-manifest.json", "ffprobe.exe"):
            shutil.copy2(components / name, component_staging / name)
        data = evidence / "LocalData"
        stage_local_layout(data)
        report_path = evidence / "LocalLayoutAcceptance.json"
        exit_code = run_on_private_desktop([str(harness), str(data), str(report_path)], staging, 120)
        report = json.loads(report_path.read_text(encoding="utf-8")) if report_path.exists() else {
            "passed": False, "error": "The Windows harness did not produce a report.", "checks": [],
        }
        current = hashlib.sha256(application.read_bytes()).hexdigest().upper()
        copied = hashlib.sha256(tested_app.read_bytes()).hexdigest().upper()
        passed = exit_code == 0 and report["passed"] and current == copied == application_hash
        report.update({
            "passed": passed, "application": str(application), "applicationSha256": application_hash,
            "originalSha256After": current, "copiedSha256After": copied, "harnessExitCode": exit_code,
            "checkedAtUtc": datetime.now(timezone.utc).isoformat(),
            "desktop": "Inactive Windows desktop, with actual WinForms paint and real local files",
        })
        write_json(report_path, report)
        print(report_path)
        print(f"{len(report['checks'])} checks, {sum(not check['passed'] for check in report['checks'])} failed")
        if report["error"]:
            print(report["error"])
        return 0 if passed else 1

    runs = {}
    for fixture, track_count in [("empty", 0), ("populated", args.tracks)]:
        data = evidence / fixture
        stage_fixture(data, track_count)
        report_path = evidence / f"{fixture}.json"
        exit_code = run_on_private_desktop(
            [str(harness), str(data), str(report_path), str(track_count), str(args.rounds)], staging, 180,
        )
        report = json.loads(report_path.read_text(encoding="utf-8")) if report_path.exists() else {
            "passed": False, "failure": "The Windows harness did not produce a report.", "checks": [], "samples": [],
        }
        failures = [check for check in report["checks"] if not check["passed"]]
        runs[fixture] = {
            "passed": exit_code == 0 and report["passed"], "exitCode": exit_code,
            "report": report_path.name, "error": report["failure"],
            "clientSize": report.get("clientSize"), "checkCount": len(report["checks"]), "failures": failures,
            "timingsMs": summarize(report["samples"]), "fixtureTracksPerList": track_count,
        }

    copied_hash = hashlib.sha256(tested_app.read_bytes()).hexdigest().upper()
    original_hash = hashlib.sha256(application.read_bytes()).hexdigest().upper()
    passed = copied_hash == original_hash == application_hash and all(run["passed"] for run in runs.values())
    summary = evidence / "NavigationAcceptance.json"
    write_json(summary, {
        "passed": passed, "checkedAtUtc": datetime.now(timezone.utc).isoformat(), "application": str(application),
        "applicationSha256": application_hash, "copiedSha256After": copied_hash, "originalSha256After": original_hash,
        "rounds": args.rounds, "measurement": {
            "clickMs": "Sidebar button click dispatch through the application handler, on the WinForms UI thread",
            "readyMs": "From click until expected view and rows, after yielding to the message loop and servicing paint",
            "desktop": "Inactive Windows desktop, no user focus or input affected; no visible desktop frame timing",
            "warmup": "First cycle retained in raw samples and excluded from the percentile summaries",
            "clientSize": "Restore the same resized client area before timing each click",
        }, "runs": runs,
    })
    print(summary)
    for fixture, run in runs.items():
        print(f"{fixture}: {run['checkCount']} checks, {len(run['failures'])} failed, exit code {run['exitCode']}")
        if run["error"]:
            print(run["error"])
    return 0 if passed else 1


if __name__ == "__main__":
    raise SystemExit(main())
