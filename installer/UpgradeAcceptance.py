"""Verify installer upgrade and rollback for isolated, disposable native Windows profiles."""
from datetime import datetime, timezone
import argparse
import ctypes
from ctypes import wintypes
import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import subprocess
import sys
import time
import winreg
from uuid import uuid4

APP_REGISTRY = r"Software\Microsoft\Windows\CurrentVersion\Uninstall\{7AEAB1E2-4740-44EA-9EEC-1186AE7647AF}_is1"
ASSETS = ("library.json", "playlists.json", "playback-queue.json", "history.json")
SETTINGS = ("Language", "ThemeMode", "ReadingPoints", "CacheDirectory", "MinimizeOnClose", "Desktop")

def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()

def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))

def write(path, value):
    path.write_text(json.dumps(value, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

def launch(exe, expected_version):
    user = ctypes.windll.user32
    user.IsWindowVisible.argtypes = [wintypes.HWND]
    user.GetWindowTextW.argtypes = [wintypes.HWND, wintypes.LPWSTR, ctypes.c_int]
    user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user.PostMessageW.argtypes = [wintypes.HWND, ctypes.c_uint, wintypes.WPARAM, wintypes.LPARAM]
    callback_type = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    user.EnumWindows.argtypes = [callback_type, wintypes.LPARAM]
    runner = subprocess.Popen([str(exe)], cwd=exe.parent)
    found = []
    @callback_type
    def find(hwnd, ignored):
        pid = wintypes.DWORD()
        user.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if pid.value == runner.pid and user.IsWindowVisible(hwnd):
            title = ctypes.create_unicode_buffer(256)
            user.GetWindowTextW(hwnd, title, len(title))
            if any(title.value == name + " v" + expected_version for name in ("YRT音乐", "YRT音樂", "YRT Music")):
                found.append(hwnd)
        return True
    try:
        limit = time.monotonic() + 20
        while not found and runner.poll() is None and time.monotonic() < limit:
            user.EnumWindows(find, 0)
            time.sleep(0.08)
        if not found:
            raise RuntimeError(f"Could not find native v{expected_version} window")
        if not user.PostMessageW(found[0], 0x10, 0, 0) or runner.wait(timeout=18):
            raise RuntimeError(f"v{expected_version} did not exit normally")
    finally:
        if runner.poll() is None:
            runner.terminate()
            runner.wait(timeout=8)

def registrations():
    hits = []
    for hive in (winreg.HKEY_CURRENT_USER, winreg.HKEY_LOCAL_MACHINE):
        for view in (winreg.KEY_WOW64_32KEY, winreg.KEY_WOW64_64KEY):
            try:
                with winreg.OpenKey(hive, APP_REGISTRY, 0, winreg.KEY_READ | view) as key:
                    value, _ = winreg.QueryValueEx(key, "InstallLocation")
                    hits.append(Path(value).resolve())
            except FileNotFoundError:
                pass
    return hits

def verify_setup(path, version, local_trial):
    record = read(path.with_suffix(".build.json"))
    if (not record["passed"] or record["version"] != version or record["targetArchitecture"] != "x64"
            or record["signed"] is not True or bool(record.get("localTrial")) != local_trial
            or sha(path) != record["installerSha256"].upper()):
        raise ValueError(f"Setup or its signing/build evidence does not match v{version}")
    return record

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, required=True)
    parser.add_argument("--candidate", type=Path, required=True)
    parser.add_argument("--baseline-version", choices=("1.4.0", "1.4.1"), default="1.4.0")
    parser.add_argument("--test-root", type=Path, required=True)
    parser.add_argument("--report", type=Path, required=True)
    args = parser.parse_args()
    baseline, candidate = args.baseline.resolve(strict=True), args.candidate.resolve(strict=True)
    original = verify_setup(baseline, args.baseline_version, args.baseline_version == "1.4.1")
    upgrade = verify_setup(candidate, "1.4.1", True)
    if registrations():
        raise RuntimeError("The current Windows user already has a registered YRT installation. Test safely on a separate account.")
    root = args.test_root.resolve() / ("U" + uuid4().hex[:7])
    root.mkdir(parents=True)
    target = root / "Music App"
    executable = target / "YRTMusic.exe"
    data = target / "data"
    backup = root / "Backup"
    backup.mkdir()
    helper = Path(__file__).resolve().parents[1] / "qa/Run-NavigationAcceptance.py"
    spec = importlib.util.spec_from_file_location("desktop", helper)
    desktop = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(desktop)
    checks = []

    def installed(record):
        if not executable.is_file() or sha(executable) != record["applicationSha256"].upper():
            raise RuntimeError("The test installation contains different application bytes.")
        if not registrations() or set(registrations()) != {target.resolve()}:
            raise RuntimeError("The installer registered a path outside the intended test folder.")

    def install(setup, record, stage):
        if any(path != target.resolve() for path in registrations()):
            raise RuntimeError("Installation registry changed outside the owned test path.")
        subprocess.run([str(setup), "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART",
                        "/ACCEPTRIGHTS=YES", "/ACCEPTCOMPONENTTERMS=YES", "/NOICONS", "/TASKS=",
                        f"/DIR={target}", f"/LOG={root / (stage + '.log')}"], check=True,
                       timeout=150, creationflags=subprocess.CREATE_NO_WINDOW)
        installed(record)
        checks.append(stage + ": setup installed the expected signed application")

    def boot(version):
        result = desktop.run_on_private_desktop(
            [sys.executable, "-B", str(Path(__file__).resolve()), "--launch", str(executable), version],
            target, 42)
        if result != 0:
            raise RuntimeError(f"The isolated native v{version} first-run or shutdown failed, exit {result}")
        checks.append("Started and cleanly closed v" + version)

    report = {"passed": False, "startedAtUtc": datetime.now(timezone.utc).isoformat(),
              "windowsHost": True, "scope": "Disposable custom directory, exact old/new x64 installers, no global application processes touched.",
              "testRoot": str(root), "checks": checks}
    try:
        install(baseline, original, "Baseline")
        fixtures = root / "Fixtures"
        desktop.stage_fixture(fixtures, 3)
        data.mkdir(exist_ok=True)
        for name in ("settings.json", "library.json", "playlists.json"):
            shutil.copy2(fixtures / name, data / name)
        cache = root / "Custom Cache"
        cache.mkdir()
        cache_file = cache / "retain.txt"
        cache_file.write_text("YRT Music isolated upgrade fixture\n", encoding="utf-8")
        preferences = read(data / "settings.json")
        preferences.update(ThemeMode="Dark", CacheDirectory=str(cache), MinimizeOnClose=False)
        preferences["Desktop"] = {"AutomaticUpdates": False, "AutoPlay": False, "WarmHome": False,
                                  "DesktopLyrics": False, "OpenLyricsOnStartup": False,
                                  "GlobalShortcuts": False, "MultimediaKeys": False}
        write(data / "settings.json", preferences)
        playlist = read(data / "playlists.json")["Playlists"][0]["Tracks"]
        write(data / "playback-queue.json", {"SchemaVersion": 1, "CurrentIndex": 1,
                                          "Tracks": playlist, "PlayNext": [2]})
        downloaded = next((fixtures / "Media").glob("*.wav"))
        write(data / "history.json", [{"Id": "covered-upgrade-audio", "Title": "QA Audio",
              "Artist": "Fixture", "SourcePage": "https://www.gequhai.com/play/2",
              "State": "Completed", "Detail": "", "FilePath": str(downloaded),
              "UpdatedAt": "2026-11-01T08:00:00+08:00"}])
        boot(args.baseline_version)
        canonical = {key: read(data / "settings.json").get(key) for key in SETTINGS}
        for name in ("settings.json",) + ASSETS:
            shutil.copy2(data / name, backup / name)
        persisted = {name: sha(data / name) for name in ASSETS}
        pristine = {"media": sha(downloaded), "externalCache": sha(cache_file)}
        report["baselineUserState"] = {"settingsKeys": sorted(canonical), "files": persisted, **pristine}

        def preserved(label):
            current = read(data / "settings.json")
            if (any(current.get(key) != value for key, value in canonical.items()) or
                any(sha(data / name) != digest for name, digest in persisted.items()) or
                sha(downloaded) != pristine["media"] or sha(cache_file) != pristine["externalCache"]):
                raise RuntimeError(f"{label} changed the user fixture.")
            checks.append(label + ": retained settings, playlists, queue, history, media and custom cache")

        install(candidate, upgrade, "Upgrade")
        preserved("Before first upgraded launch")
        boot("1.4.1")
        preserved("After first upgraded launch")
        for name in ("settings.json",) + ASSETS:
            shutil.copy2(backup / name, data / name)
        install(baseline, original, "Rollback")
        boot(args.baseline_version)
        preserved("After backup restore and rollback")
        report["passed"] = True
    finally:
        try:
            if registrations() and set(registrations()) == {target.resolve()}:
                uninstaller = next((target / "Info/Uninstall").glob("unins*.exe"), None)
                if uninstaller is None:
                    raise RuntimeError("The owned test registration has no uninstaller.")
                subprocess.run([str(uninstaller), "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART",
                                f"/LOG={root / 'Cleanup.log'}"], check=True, timeout=120,
                               creationflags=subprocess.CREATE_NO_WINDOW)
                if registrations() or executable.exists():
                    raise RuntimeError("The owned test installation was not completely unregistered.")
                checks.append("Uninstalled only the owned test installation")
        except Exception as error:
            report["passed"] = False
            report["cleanupError"] = str(error)
            raise
        finally:
            report["completedAtUtc"] = datetime.now(timezone.utc).isoformat()
            report["checks"] = checks
            write(args.report, report)
    print(json.dumps({"passed": report["passed"], "checks": len(checks), "report": str(args.report)}, ensure_ascii=False))

if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "--launch":
        launch(Path(sys.argv[2]), sys.argv[3])
    else:
        main()
