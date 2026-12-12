"""Run audio-history behavior on an isolated copy of an exact application."""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--application", type=Path, required=True)
parser.add_argument("--evidence", type=Path, required=True)
parser.add_argument("--expect-duplicate-failure", action="store_true")
args = parser.parse_args()
root = args.evidence.resolve()
runtime = root / "Runtime"
runtime.mkdir(parents=True, exist_ok=False)
application = args.application.resolve(strict=True)
app = runtime / "YRTMusic.exe"
shutil.copy2(application, app)
config = application.with_suffix(".exe.config")
shutil.copy2(config, app.with_suffix(".exe.config"))
src = Path(__file__).resolve().parent
runner = runtime / "AudioDownloadHistoryAcceptance.exe"
compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
subprocess.run([str(compiler), "/nologo", "/target:winexe", "/platform:x64", "/codepage:65001",
                f"/win32manifest:{src.parent / 'src/app.manifest'}", f"/r:{app}", f"/out:{runner}",
                "/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll",
                str(src / "AudioDownloadHistoryAcceptance.cs")], check=True, cwd=runtime)
shutil.copy2(config, runner.with_suffix(".exe.config"))
spec = importlib.util.spec_from_file_location("desktop", src / "Run-NavigationAcceptance.py")
desktop = importlib.util.module_from_spec(spec)
spec.loader.exec_module(desktop)
result = desktop.run_on_private_desktop([str(runner), str(root)], runtime, 40)
file = root / "AudioDownloadHistoryAcceptance.json"
report = json.loads(file.read_text(encoding="utf-8-sig"))
report["applicationSha256"] = hashlib.sha256(application.read_bytes()).hexdigest().upper()
if hashlib.sha256(app.read_bytes()).hexdigest().upper() != report["applicationSha256"]:
    raise ValueError("Application bytes changed during the isolated test.")
file.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
failed = [name for name, passed in report["checks"].items() if not passed]
print(json.dumps({"passed": report["passed"], "checks": len(report["checks"]), "failed": failed, "error": report["error"]}, ensure_ascii=False))
if args.expect_duplicate_failure:
    raise SystemExit(0 if result and "Two selected records for the same canonical source are retried only once" in failed else 1)
raise SystemExit(0 if not result and report["passed"] else 1)
