"""YRT-GPT. Observe bundled version lines with an intentionally invalid offline input."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys

directory = Path(sys.argv[1]).resolve()
tool = directory / "yt-dlp.exe"
command = [str(tool), "--ignore-config", "--no-update", "--no-cache-dir", "--no-plugin-dirs",
           "--no-colors", "--proxy", "", "--verbose", "--simulate", "--default-search", "error",
           "--ffmpeg-location", str(directory), "--js-runtimes", "deno:"+str(directory/"deno.exe"),
           "owned-invalid-offline-fixture"]
result = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=20,
                        creationflags=subprocess.CREATE_NO_WINDOW, check=False)
prefixes = ("[debug] yt-dlp version", "[debug] Python", "[debug] exe versions", "[debug] Optional libraries",
            "[debug] JS runtimes", "[debug] Request Handlers")
lines = [line for line in result.stderr.decode("utf-8", "replace").splitlines() if line.startswith(prefixes)]
report = {"editor":"YRT-GPT", "toolSha256":hashlib.sha256(tool.read_bytes()).hexdigest().upper(),
          "exitCode":result.returncode, "invalidOfflineInputIntentional":True,
          "networkRequested":False,"rawProxyMapOrUrlsPersisted":False,"observedVersionLines":lines}
Path(sys.argv[2]).write_text(json.dumps(report,indent=2),encoding="utf-8")
print(json.dumps(report))
