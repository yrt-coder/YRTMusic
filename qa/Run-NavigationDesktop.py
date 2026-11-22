"""Prepare offline fixtures and verify the target of a Windows Computer Use run."""

import argparse
import ctypes
from ctypes import wintypes
from datetime import datetime, timedelta, timezone
import hashlib
import json
import math
from pathlib import Path
import shutil
import struct
import subprocess
import time
import wave
import zlib


def executable_hash(application):
    with application.open("rb") as executable:
        return hashlib.file_digest(executable, "sha256").hexdigest().upper()


def save_json(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def embedded_cover_fixture(path, album, index, encoder):
    side = 104
    seed = [(16, 104, 131), (134, 60, 108), (81, 101, 44)][index - 1]
    rows = bytearray()
    for y in range(side):
        rows.append(0)
        for x in range(side):
            light = 50 + int(43 * math.sin(x / 15 + index) * math.cos(y / 16))
            if (x - 52) ** 2 + (y - 50) ** 2 < (24 + index * 4) ** 2:
                light += 57
            rows.extend(min(255, base + light) for base in seed)

    def chunk(kind, content):
        return struct.pack(">I", len(content)) + kind + content + struct.pack(">I", zlib.crc32(kind + content))

    cover = path.with_suffix(".png")
    cover.write_bytes(
        b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">2I5B", side, side, 8, 2, 0, 0, 0))
        + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")
    )
    target = path.with_suffix(".mp3")
    subprocess.run([
        str(encoder), "-v", "error", "-nostdin", "-i", str(path), "-i", str(cover), "-map", "0:a", "-map", "1:v",
        "-c:a", "libmp3lame", "-c:v", "copy", "-id3v2_version", "3", "-disposition:v", "attached_pic",
        "-metadata", f"album={album}", str(target),
    ], check=True, timeout=20, creationflags=0x08000000)
    return target


def prepare(evidence, application, expected_sha256, local_layout=False, lyrics_fixture=False):
    application = application.resolve(strict=True)
    if application.name.lower() != "yrtmusic.exe":
        raise ValueError("Expected a YRTMusic.exe candidate")
    actual_hash = executable_hash(application)
    if actual_hash != expected_sha256.upper():
        raise ValueError("The candidate executable does not match the expected SHA-256")
    evidence = evidence.resolve()
    evidence.mkdir(parents=True, exist_ok=False)
    data = evidence / "Data"
    downloads = evidence / "Downloads"
    data.mkdir()
    downloads.mkdir()
    media = data / "Media"
    media.mkdir()
    save_json(data / "settings.json", {
        "Language": "zh-CN", "ReadingPoints": 14, "ThemeMode": "Light", "Volume": 0,
        "CacheDirectory": str(data / "Cache"), "CachePrefetchMode": "Standard loading",
        "MinimizeOnClose": False, "LyricsDownloadFolder": str(downloads), "Keyword": "",
    })

    songs, files = [], []
    now = datetime.now(timezone.utc)
    encoder = application.parent / "Components/YouTube/ffmpeg.exe"
    if local_layout:
        manifest = json.loads((encoder.parent / "component-manifest.json").read_text(encoding="utf-8-sig"))
        expected_encoder_hash = next(item["sha256"].upper() for item in manifest["files"] if item["name"] == "ffmpeg.exe")
        if executable_hash(encoder) != expected_encoder_hash:
            raise ValueError("The fixture encoder does not match the application component manifest")
    for index in range(1, 2 if lyrics_fixture else 10):
        source_id = f"{index:032x}"
        title = "夜色穿过长桥" if lyrics_fixture else f"本地测试音轨 {index:02d}"
        path = media / f"Local fixture {index:02d}.wav"
        seconds = 90 if lyrics_fixture else 3 + index if local_layout else 3
        samples = 8000 * seconds
        with wave.open(str(path), "wb") as audio:
            audio.setparams((1, 2, 8000, samples, "NONE", "not compressed"))
            data_bytes = bytes(samples * 2) if lyrics_fixture else b"".join(
                struct.pack("<h", int(1000 * math.sin(sample * math.tau / 20))) for sample in range(samples))
            audio.writeframes(data_bytes)
        if lyrics_fixture:
            cover = application.parent.parent / "Workspace-Design-Review-Media" / "Original cover.png"
            encoder = application.parent / "Components" / "YouTube" / "ffmpeg.exe"
            if cover.is_file() and encoder.is_file():
                art = media / "Original cover.png"
                shutil.copy2(cover, art)
                tagged_path = path.with_suffix(".mp3")
                subprocess.run([str(encoder), "-nostdin", "-hide_banner", "-loglevel", "error", "-i", str(path),
                                "-i", str(art), "-map", "0:a:0", "-map", "1:v:0", "-c:a", "libmp3lame", "-b:a", "64k",
                                "-c:v", "png", "-id3v2_version", "3", "-disposition:v:0", "attached_pic", str(tagged_path)],
                               check=True, timeout=20, creationflags=subprocess.CREATE_NO_WINDOW)
                path = tagged_path
        if local_layout and index <= 3:
            path = embedded_cover_fixture(path, f"Local Studio {index:02d}", index, encoder)
        elif local_layout and index % 3:
            album = (f"Local Studio {index:02d}\x00").encode("ascii")
            tag = b"INFOIPRD" + struct.pack("<I", len(album)) + album + bytes(len(album) % 2)
            content = path.read_bytes() + b"LIST" + struct.pack("<I", len(tag)) + tag
            path.write_bytes(content[:4] + struct.pack("<I", len(content) - 8) + content[8:])
        provider = "gequhai" if local_layout and index == 1 else "local"
        if provider == "gequhai":
            source_id = "2213"
        item = {
            "Key": f"{len(provider)}:{provider}{len(source_id)}:{source_id}", "ProviderId": provider, "SourceId": source_id,
            "Title": title, "Artist": "合成界面测试" if lyrics_fixture else "界面测试", "FilePath": str(path),
            "DurationSeconds": seconds,
            "State": "Completed", "AddedUtc": now.isoformat(),
        }
        if provider == "gequhai":
            item["SourcePage"] = "https://www.gequhai.com/play/2213"
        songs.append({**item, "Favorite": index % 2 == 1,
                      "LastPlayedUtc": (now - timedelta(minutes=index)).isoformat() if index <= 3 else None})
        files.append({**item, "Id": f"{index:032x}", "SongKey": item["Key"], "IsImported": provider == "local",
                      "IsDownloaded": local_layout and index <= 2})

    save_json(data / "library.json", {"SchemaVersion": 1, "RetentionDays": 30,
                                    "Songs": songs, "Files": files, "RecycleBin": [], "ImportedHistoryIds": []})
    save_json(data / "playlists.json", {"SchemaVersion": 1, "Playlists": [{
        "Id": "46ef77dbd18c45438bec7879dbc0101a", "Name": "界面测试歌单", "IsFavorite": True,
        "Tracks": [{key: value for key, value in song.items() if key != "FilePath"} for song in songs[5:7]],
    }]})
    launch = {"application": str(application), "applicationSha256": actual_hash,
              "cwd": str(application.parent), "arguments": [f"--data-dir={data}", f"--output-dir={downloads}"],
              "expectedRows": {"Recent": 3, "Favorites": 5, "Local": 9, "Playlist": 2},
              "playlist": {"name": "界面测试歌单", "titles": [song["Title"] for song in songs[5:7]]}}
    if lyrics_fixture:
        lines = ["夜色穿过长桥", "风把水面吹成微光", "末班车绕过旧广场", "灯影落在青石街上",
                 "远山还留着一线天光", "我们沿着河岸慢慢走", "月亮浮在安静的窗", "把这片夜色收好",
                 "远处有树影轻轻晃", "每一扇窗都亮得温柔", "酒馆门口挂着小铃铛", "风声和脚步渐渐远去",
                 "桥下照见流动的星光", "道路转向静默的山岗", "这一夜不必急着说完", "让明天顺着河回航"]
        cues = {index * 5 + 1: text for index, text in enumerate(lines)}
        path.with_suffix(".lrc").write_text("\n".join(
            f"[{second // 60:02d}:{second % 60:02d}.00]{text}" for second, text in cues.items()) + "\n", encoding="utf-8")
        launch["lyricsFixture"] = {"title": title, "duration": seconds, "cues": cues,
                                   "embeddedArtwork": path.suffix.lower() == ".mp3"}
        launch["expectedRows"] = {"Recent": 1, "Favorites": 1, "Local": 1, "Playlist": 0}
    if local_layout:
        launch["localLayout"] = {"local": 9, "downloaded": 2, "active": 0,
                                 "album": "Local Studio 01", "downloadedTitle": songs[0]["Title"],
                                 "source": "gequhai"}
    save_json(evidence / "Launch.json", launch)
    return launch


def inspect_window(hwnd, pid, application):
    user = ctypes.WinDLL("user32", use_last_error=True)
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    user.SetProcessDpiAwarenessContext.argtypes = [wintypes.HANDLE]
    user.SetProcessDpiAwarenessContext(wintypes.HANDLE(-4))
    user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user.GetWindowThreadProcessId.restype = wintypes.DWORD
    user.GetWindowRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
    user.GetWindowRect.restype = wintypes.BOOL
    user.GetForegroundWindow.restype = wintypes.HWND
    user.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    user.IsWindowVisible.argtypes = [wintypes.HWND]
    user.IsIconic.argtypes = [wintypes.HWND]
    kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.QueryFullProcessImageNameW.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR,
                                                 ctypes.POINTER(wintypes.DWORD)]
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]

    owner = wintypes.DWORD()
    if not user.GetWindowThreadProcessId(hwnd, ctypes.byref(owner)) or owner.value != pid:
        raise ValueError("Window does not belong to the launched candidate process")
    handle = kernel.OpenProcess(0x1000, False, pid)
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        image = ctypes.create_unicode_buffer(32768)
        length = wintypes.DWORD(len(image))
        if not kernel.QueryFullProcessImageNameW(handle, 0, image, ctypes.byref(length)):
            raise ctypes.WinError(ctypes.get_last_error())
        if Path(image.value).resolve(strict=True) != application.resolve(strict=True):
            raise ValueError("Window process is not running the authorized executable")
    finally:
        kernel.CloseHandle(handle)
    if not user.IsWindowVisible(hwnd) or user.IsIconic(hwnd):
        raise ValueError("Candidate window is not visible")
    rect = wintypes.RECT()
    if not user.GetWindowRect(hwnd, ctypes.byref(rect)):
        raise ctypes.WinError(ctypes.get_last_error())
    title = ctypes.create_unicode_buffer(1024)
    user.GetWindowTextW(hwnd, title, len(title))
    return {"pid": pid, "hwnd": hwnd, "title": title.value, "foreground": user.GetForegroundWindow() == hwnd,
            "bounds": [rect.left, rect.top, rect.right, rect.bottom]}


def guard(evidence, application, expected_sha256, timeout, local_layout=False, lyrics_fixture=False):
    user = ctypes.WinDLL("user32", use_last_error=True)
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    user.GetThreadDesktop.argtypes = [wintypes.DWORD]
    user.GetThreadDesktop.restype = wintypes.HANDLE
    user.OpenInputDesktop.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    user.OpenInputDesktop.restype = wintypes.HANDLE
    user.CloseDesktop.argtypes = [wintypes.HANDLE]
    user.GetUserObjectInformationW.argtypes = [wintypes.HANDLE, ctypes.c_int, wintypes.LPVOID,
                                              wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]
    user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    user.IsWindowVisible.argtypes = [wintypes.HWND]
    user.SetForegroundWindow.argtypes = [wintypes.HWND]
    user.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    user.PostMessageW.restype = wintypes.BOOL
    callback_type = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    user.EnumWindows.argtypes = [callback_type, wintypes.LPARAM]

    def desktop_name(handle):
        name = ctypes.create_unicode_buffer(256)
        ok = handle and user.GetUserObjectInformationW(handle, 2, name, ctypes.sizeof(name), None)
        return name.value if ok else ""

    def desktop_available():
        desktop = user.OpenInputDesktop(0, False, 0x0001)
        try:
            return desktop_name(desktop) == "Default"
        finally:
            if desktop:
                user.CloseDesktop(desktop)

    current = user.GetThreadDesktop(kernel.GetCurrentThreadId())
    if desktop_name(current) != "Default" or not desktop_available():
        raise RuntimeError("The normal interactive Windows desktop is unavailable")

    evidence = evidence.resolve()
    launch = prepare(evidence, application, expected_sha256, local_layout, lyrics_fixture)
    application = Path(launch["application"])
    process = subprocess.Popen([str(application), *launch["arguments"]], cwd=launch["cwd"])
    hwnd = None

    @callback_type
    def match_window(candidate, _parameter):
        nonlocal hwnd
        owner = wintypes.DWORD()
        user.GetWindowThreadProcessId(candidate, ctypes.byref(owner))
        if owner.value != process.pid or not user.IsWindowVisible(candidate):
            return True
        title = ctypes.create_unicode_buffer(1024)
        user.GetWindowTextW(candidate, title, len(title))
        if title.value.startswith(("YRT Music v", "YRT音乐 v", "YRT音樂 v", "YRT 音乐下载 v", "YRT 音樂下載 v")):
            hwnd = candidate
            return False
        return True

    state = {"pid": process.pid, "closedNormally": False}
    try:
        startup_deadline = time.monotonic() + 20
        while not hwnd and process.poll() is None and time.monotonic() < startup_deadline:
            user.EnumWindows(match_window, 0)
            if not hwnd:
                time.sleep(0.08)
        if not hwnd:
            raise RuntimeError("No visible main window for the candidate process")
        target = inspect_window(hwnd, process.pid, application)
        if not target["foreground"]:
            user.SetForegroundWindow(hwnd)
        target = inspect_window(hwnd, process.pid, application)
        requests = evidence / "Checks"
        requests.mkdir()
        save_json(evidence / "DesktopTarget.json", target)
        deadline = time.monotonic() + timeout
        processed = set()
        while process.poll() is None and time.monotonic() < deadline and not (evidence / "DesktopDone").exists():
            for request in requests.glob("*.request"):
                if request.name in processed:
                    continue
                try:
                    if not desktop_available():
                        raise RuntimeError("The normal interactive Windows desktop is no longer available")
                    result = inspect_window(hwnd, process.pid, application)
                except (OSError, ValueError, RuntimeError) as error:
                    result = {"error": str(error)}
                output = request.with_suffix(".json")
                temporary = output.with_suffix(".tmp")
                save_json(temporary, result)
                temporary.replace(output)
                processed.add(request.name)
            time.sleep(0.035)
        state["receivedDone"] = (evidence / "DesktopDone").exists()
    except (OSError, ValueError, RuntimeError) as error:
        state["error"] = str(error)
        raise
    finally:
        if process.poll() is None and hwnd:
            try:
                inspect_window(hwnd, process.pid, application)
                if user.PostMessageW(hwnd, 0x0010, 0, 0):
                    process.wait(timeout=8)
                    state["closedNormally"] = True
            except (OSError, ValueError, subprocess.TimeoutExpired) as error:
                state["closeError"] = str(error)
        state["exitCode"] = process.poll()
        state["applicationSha256After"] = executable_hash(application)
        save_json(evidence / "DesktopCleanup.json", state)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    stage = commands.add_parser("prepare")
    stage.add_argument("--evidence", required=True, type=Path)
    stage.add_argument("--application", required=True, type=Path)
    stage.add_argument("--expected-sha256", required=True)
    stage.add_argument("--local-layout", action="store_true")
    stage.add_argument("--lyrics-fixture", action="store_true")
    live = commands.add_parser("guard")
    live.add_argument("--evidence", required=True, type=Path)
    live.add_argument("--application", required=True, type=Path)
    live.add_argument("--expected-sha256", required=True)
    live.add_argument("--timeout", type=int, default=100)
    live.add_argument("--local-layout", action="store_true")
    live.add_argument("--lyrics-fixture", action="store_true")
    inspect = commands.add_parser("inspect")
    inspect.add_argument("--hwnd", required=True, type=int)
    inspect.add_argument("--pid", required=True, type=int)
    inspect.add_argument("--application", required=True, type=Path)
    args = parser.parse_args()
    if args.command == "guard":
        guard(args.evidence, args.application, args.expected_sha256, args.timeout, args.local_layout, args.lyrics_fixture)
        return
    result = (prepare(args.evidence, args.application, args.expected_sha256, args.local_layout, args.lyrics_fixture) if args.command == "prepare"
              else inspect_window(args.hwnd, args.pid, args.application))
    print(json.dumps(result))


if __name__ == "__main__":
    main()
