"""Check exclusive ownership of a YRT profile on an isolated Windows desktop."""
import argparse
import ctypes as c
from ctypes import wintypes as w
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import time


def exercise(application, evidence):
    user = c.windll.user32
    callback = c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
    user.EnumWindows.argtypes = [callback, w.LPARAM]
    user.EnumChildWindows.argtypes = [w.HWND, callback, w.LPARAM]
    user.IsWindowVisible.argtypes = [w.HWND]
    user.GetWindowThreadProcessId.argtypes = [w.HWND, c.POINTER(w.DWORD)]
    user.GetClassNameW.argtypes = [w.HWND, w.LPWSTR, c.c_int]
    user.GetWindowTextW.argtypes = [w.HWND, w.LPWSTR, c.c_int]
    user.PostMessageW.argtypes = [w.HWND, w.UINT, w.WPARAM, w.LPARAM]
    user.GetDlgItem.argtypes = [w.HWND, c.c_int]
    user.GetDlgItem.restype = w.HWND
    processes = []
    checks = {}

    def window(process):
        found = []

        @callback
        def collect(handle, unused):
            owner = w.DWORD()
            user.GetWindowThreadProcessId(handle, c.byref(owner))
            if owner.value == process.pid and user.IsWindowVisible(handle):
                kind = c.create_unicode_buffer(256)
                user.GetClassNameW(handle, kind, len(kind))
                if kind.value == "#32770" or kind.value.startswith("WindowsForms10.Window"):
                    found.append((handle, kind.value))
            return True

        user.EnumWindows(collect, 0)
        return found[0] if found else None

    def launch(data):
        settings = {"Language": "en", "MinimizeOnClose": False, "Desktop": {"WarmHome": False, "AutomaticUpdates": False}}
        data.mkdir(exist_ok=True)
        target = data / "settings.json"
        if not target.exists():
            target.write_text(json.dumps(settings), encoding="utf-8")
        process = subprocess.Popen([str(application), f"--data-dir={data}"], cwd=application.parent)
        processes.append(process)
        end = time.monotonic() + 15
        while process.poll() is None and time.monotonic() < end:
            seen = window(process)
            if seen:
                return process, seen
            time.sleep(.06)
        raise RuntimeError("No native window from the isolated application.")

    def close(process, seen):
        handle, kind = seen
        ok = user.GetDlgItem(handle, 1) if kind == "#32770" else None
        user.PostMessageW(ok or handle, 0x00F5 if ok else 0x0010, 0, 0)
        return process.wait(timeout=12) == 0

    def has_profile_notice(handle):
        messages = []

        @callback
        def collect(child, unused):
            message = c.create_unicode_buffer(512)
            user.GetWindowTextW(child, message, len(message))
            messages.append(message.value)
            return True

        user.EnumChildWindows(handle, collect, 0)
        return any(needle in message for message in messages for needle in
                   ("already using this data folder", "已在使用此资料目录", "已在使用此資料目錄"))

    error = None
    try:
        data = evidence / "Profile"
        first, first_window = launch(data)
        checks["First launch opens the application"] = first_window[1] != "#32770"
        second, second_window = launch(data)
        checks["Duplicate launch is stopped with an actionable notice"] = (
            second_window[1] == "#32770" and has_profile_notice(second_window[0]))
        checks["Duplicate notice closes normally"] = close(second, second_window)
        checks["Original window remains open"] = first.poll() is None and window(first) is not None
        alternate, alternate_window = launch(evidence / "OtherProfile")
        checks["Separate profile can run independently"] = alternate_window[1] != "#32770" and close(alternate, alternate_window)
        checks["Original window exits normally"] = close(first, first_window)
        restarted, restarted_window = launch(data)
        checks["Original profile can reopen after exit"] = restarted_window[1] != "#32770" and close(restarted, restarted_window)
    except Exception as ex:
        error = str(ex)
    finally:
        for process in processes:
            if process.poll() is None:
                process.terminate()
                process.wait(timeout=5)
    result = {"passed": error is None and all(checks.values()), "checks": checks, "error": error,
              "applicationSha256": hashlib.sha256(application.read_bytes()).hexdigest().upper()}
    (evidence / "ProfileInstanceAcceptance.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    return 0 if result["passed"] else 1


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "--exercise":
        sys.exit(exercise(Path(sys.argv[2]), Path(sys.argv[3])))
    from importlib.util import module_from_spec, spec_from_file_location
    start = argparse.ArgumentParser(description=__doc__)
    start.add_argument("--application", type=Path, required=True)
    start.add_argument("--evidence", type=Path, required=True)
    args = start.parse_args()
    application, evidence = args.application.resolve(strict=True), args.evidence.resolve()
    runtime = evidence / "Runtime"
    runtime.mkdir(parents=True)
    app_copy = runtime / application.name
    shutil.copy2(application, app_copy)
    shutil.copy2(application.with_suffix(".exe.config"), app_copy.with_suffix(".exe.config"))
    spec = spec_from_file_location("desktop", Path(__file__).with_name("Run-NavigationAcceptance.py"))
    desktop = module_from_spec(spec)
    spec.loader.exec_module(desktop)
    code = desktop.run_on_private_desktop([sys.executable, "-B", str(Path(__file__).resolve()),
                                          "--exercise", str(app_copy), str(evidence)], runtime, 85)
    print((evidence / "ProfileInstanceAcceptance.json").read_text(encoding="utf-8"))
    sys.exit(code)
