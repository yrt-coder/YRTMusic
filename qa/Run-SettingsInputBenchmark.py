"""Measure native Settings input against separately launched x64 WinForms test processes."""
import argparse
import hashlib
import importlib.util
import json
import math
import os
from pathlib import Path
import shutil
from statistics import median
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--baseline", type=Path, required=True)
parser.add_argument("--candidate", type=Path)
parser.add_argument("--evidence", type=Path, required=True)
parser.add_argument("--rounds", type=int, default=20)
args = parser.parse_args()
assert args.rounds > 0
evidence = args.evidence.resolve()
evidence.mkdir(parents=True, exist_ok=False)
source = Path(__file__).resolve().parent
module_spec = importlib.util.spec_from_file_location("windows_desktop", source / "Run-NavigationAcceptance.py")
desktop = importlib.util.module_from_spec(module_spec)
module_spec.loader.exec_module(desktop)

def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest().upper()

def stage(label, app):
    runtime = evidence / label
    runtime.mkdir()
    tested = runtime / "YRTMusic.exe"
    shutil.copy2(app, tested)
    config = app.with_suffix(".exe.config")
    shutil.copy2(config, tested.with_suffix(".exe.config"))
    harness = runtime / "SettingsInputBenchmark.exe"
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    subprocess.run([str(compiler), "/nologo", "/target:winexe", "/platform:x64",
                    "/codepage:65001", f"/win32manifest:{source.parent / 'src/app.manifest'}",
                    f"/r:{tested}", f"/out:{harness}", "/r:System.Windows.Forms.dll",
                    "/r:System.Drawing.dll", "/r:System.Web.Extensions.dll",
                    str(source / "SettingsInputBenchmark.cs")], check=True, cwd=runtime)
    shutil.copy2(config, harness.with_suffix(".exe.config"))
    return harness, sha(tested)

apps = {"baseline": stage("baseline", args.baseline.resolve(strict=True))}
if args.candidate:
    apps["candidate"] = stage("candidate", args.candidate.resolve(strict=True))
samples = {label: [] for label in apps}

def series(rows, phase, key):
    measurements = sorted(sample[phase][key] for sample in rows if sample[phase][key] >= 0)
    if not measurements:
        return None
    return {"samples": len(measurements), "p50": round(median(measurements), 2),
            "p95": round(measurements[math.ceil(len(measurements) * .95) - 1], 2)}

for run in range(1, args.rounds + 1):
    order = list(apps)
    if run % 2 == 0:
        order.reverse()
    for label in order:
        harness, digest = apps[label]
        folder = harness.parent / f"{run:02}"
        folder.mkdir()
        code = desktop.run_on_private_desktop([str(harness), str(folder)], harness.parent, 32)
        report = json.loads((folder / "measurement.json").read_text(encoding="utf-8"))
        if code or not report["passed"] or report["measurement"]["dpi"] != 168:
            raise RuntimeError(f"{label} run {run} did not complete with 175% DPI: {report}")
        samples[label].append(report["measurement"])
    if run in (1, 5, 10, 15, 20, args.rounds):
        print(f"Finished {run}/{args.rounds} pairs", flush=True)

variants = {}
for label, rows in samples.items():
    harness, digest = apps[label]
    if sha(harness.parent / "YRTMusic.exe") != digest:
        raise RuntimeError("The measured application changed.")
    variants[label] = {"applicationSha256": digest, "samples": rows,
                       "summary": {phase: {key: series(rows, phase, key) for key in ("shownMs", "firstPaintMs", "inputMs")}
                                   for phase in ("cold", "warm")}}
result = {"dpi": 168, "rounds": args.rounds, "variants": variants,
          "scope": "Fresh per-sample process on the same native Windows desktop harness; posted Win32 button command and wheel input, no physical mouse gesture."}
if "candidate" in variants:
    base_cold = variants["baseline"]["summary"]["cold"]["inputMs"]["p95"]
    new_cold = variants["candidate"]["summary"]["cold"]["inputMs"]["p95"]
    result["coldInputP95ImprovementPercent"] = round(100 * (base_cold - new_cold) / base_cold, 2)
    result["coldGatePassed"] = result["coldInputP95ImprovementPercent"] >= 30
(evidence / "SettingsInputBenchmark.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
print(json.dumps({"dpi": 168, "rounds": args.rounds, "summary": {k: v["summary"] for k, v in variants.items()},
                  "coldInputP95ImprovementPercent": result.get("coldInputP95ImprovementPercent")}, ensure_ascii=False))
