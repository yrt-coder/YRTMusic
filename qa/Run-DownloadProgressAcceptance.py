"""Verify real download byte progress and workspace isolation on an isolated Windows desktop."""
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
parser.add_argument("--components", type=Path, required=True)
parser.add_argument("--evidence", type=Path, required=True)
args = parser.parse_args()
evidence = args.evidence.resolve()
runtime = evidence / "Runtime"
runtime.mkdir(parents=True, exist_ok=False)
source = Path(__file__).resolve()
application = args.application.resolve(strict=True)
app = runtime / "YRTMusic.exe"
shutil.copy2(application, app)
config = application.with_suffix(".exe.config")
shutil.copy2(config, app.with_suffix(".exe.config"))
shutil.copytree(args.components, runtime / "Components", copy_function=os.link)
runner = runtime / "DownloadProgressAcceptance.exe"
shutil.copy2(config, runner.with_suffix(".exe.config"))
compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
manifest = source.parents[1] / "src/app.manifest"
subprocess.run([str(compiler), "/nologo", "/target:winexe", "/platform:x64", "/utf8output",
                "/codepage:65001", f"/win32manifest:{manifest}", f"/r:{app}", f"/out:{runner}",
                "/r:System.Windows.Forms.dll", "/r:System.Web.Extensions.dll",
                str(source.with_name("DownloadProgressAcceptance.cs"))], check=True, cwd=runtime)
spec = importlib.util.spec_from_file_location("desktop", source.with_name("Run-NavigationAcceptance.py"))
desktop = importlib.util.module_from_spec(spec)
spec.loader.exec_module(desktop)
result = desktop.run_on_private_desktop([str(runner), str(evidence)], runtime, 65)
path = evidence / "DownloadProgressAcceptance.json"
report = json.loads(path.read_text(encoding="utf-8-sig"))
report["applicationSha256"] = hashlib.sha256(app.read_bytes()).hexdigest().upper()
if report["applicationSha256"] != hashlib.sha256(application.read_bytes()).hexdigest().upper():
    raise ValueError("The tested application differs from the input.")
path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
print(json.dumps({"passed": report["passed"], "checks": len(report["checks"]),
                  "failed": [key for key, passed in report["checks"].items() if not passed],
                  "error": report["error"], "samples": report["samples"]}, ensure_ascii=True))
raise SystemExit(0 if not result and report["passed"] else 1)
