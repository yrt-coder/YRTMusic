"""Verify Windows Shell registration with no visible test window on the normal desktop."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
from uuid import uuid4


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--expected-sha256", required=True)
    parser.add_argument("--state", choices=("registered", "absent"), default="registered")
    args = parser.parse_args()

    application = args.application.resolve(strict=True)
    evidence = args.evidence.resolve()
    source = Path(__file__).with_name("TrayShellRegistrationAcceptance.cs").resolve()
    digest = args.expected_sha256.upper()
    with application.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest().upper() != digest:
            parser.error("application SHA-256 differs from --expected-sha256")
    evidence.mkdir(parents=True, exist_ok=False)
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    manifest = source.parents[1] / "src/app.manifest"
    harness = application.parent / ("YrtTrayShellAcceptance-" + uuid4().hex + ".exe")
    config = harness.with_suffix(".exe.config")
    try:
        subprocess.run([
            str(compiler), "/nologo", "/target:winexe", "/platform:x64", "/utf8output",
            f"/win32manifest:{manifest}", f"/r:{application}", f"/out:{harness}",
            "/r:System.Windows.Forms.dll", "/r:System.Web.Extensions.dll", str(source),
        ], check=True, cwd=application.parent)
        shutil.copy2(application.with_suffix(".exe.config"), config)
        startup = subprocess.STARTUPINFO()
        startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
        startup.wShowWindow = subprocess.SW_HIDE
        tested = subprocess.run([str(harness), str(evidence), args.state],
                                cwd=application.parent, timeout=20, startupinfo=startup)
    finally:
        harness.unlink(missing_ok=True)
        config.unlink(missing_ok=True)
    result = json.loads((evidence / "TrayShellRegistrationAcceptance.json").read_text(encoding="utf-8"))
    print(json.dumps(result))
    return 0 if tested.returncode == 0 and result["passed"] and result["applicationSha256"] == digest else 1


if __name__ == "__main__":
    raise SystemExit(main())
