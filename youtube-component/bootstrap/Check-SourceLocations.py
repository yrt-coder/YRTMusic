"""Finite, unauthenticated HTTPS source-location checks; no archive bodies saved."""
from __future__ import annotations

import concurrent.futures
import json
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def check(url: str) -> dict:
    target = url
    # A public Git smart-HTTP endpoint demonstrates free copying facilities for
    # hosts that expose Git source directly rather than archive downloads.
    if "git.code.sf.net/" in target or "https.git.savannah.gnu.org/" in target:
        target = target.rstrip("/") + "/info/refs?service=git-upload-pack"
    request = urllib.request.Request(target, method="HEAD", headers={"User-Agent": "YRTMusic-source-location-review"})
    try:
        with urllib.request.urlopen(request, timeout=15) as response:
            return {"url": url, "checkedUrl": target, "verified": 200 <= response.status < 300,
                    "httpStatus": response.status, "finalHost": urllib.parse.urlparse(response.url).hostname,
                    "method": "Unauthenticated HTTPS HEAD with normal certificate verification",
                    "contentLength": response.headers.get("Content-Length")}
    except Exception as error:
        return {"url": url, "checkedUrl": target, "verified": False,
                "httpStatus": getattr(error, "code", None), "error": str(error),
                "method": "Unauthenticated HTTPS HEAD; no certificate or proxy override"}


def main() -> None:
    data = json.loads((ROOT / "source/ffmpeg-source-inventory.json").read_text())
    urls = {entry["sourceUrl"] for entry in data["selectedBuildScriptsIncludingDeclaredTransitiveDependencies"] if entry["sourceUrl"]}
    pypi = json.loads((ROOT / "source/yt-dlp-pypi-source-locations.json").read_text())
    urls.update(archive["url"] for row in pypi for archive in row.get("sourceArchives", []))
    hidden_path = ROOT / "source/yt-dlp-hidden-build-source-locations.json"
    if hidden_path.exists():
        hidden = json.loads(hidden_path.read_text(encoding="utf-8-sig"))
        urls.update(archive["url"] for row in hidden for archive in row.get("sourceArchives", []))
    npm_path = ROOT / "source/ejs-npm-source-locations.json"
    if npm_path.exists():
        urls.update(row["url"] for row in json.loads(npm_path.read_text(encoding="utf-8-sig")))
    extra_path = ROOT / "source/extra-source-locations.json"
    if extra_path.exists():
        urls.update(row["url"] for row in json.loads(extra_path.read_text(encoding="utf-8-sig")))
    urls.update({
        "https://github.com/yt-dlp/yt-dlp/releases/download/2026.10.26/yt-dlp.tar.gz",
        "https://github.com/FFmpeg/FFmpeg/archive/7adfbe40dcde598f93a6963d2f7b22cd75202ccc.tar.gz",
        "https://github.com/BtbN/FFmpeg-Builds/archive/5031c6f1082414e53688d39e521849905071070d.tar.gz",
        "https://github.com/denoland/deno/archive/v2.9.8.tar.gz",
        "https://github.com/python/cpython/archive/v3.14.10.tar.gz",
    })
    prior_path = ROOT / "source/source-location-availability.json"
    prior = {}
    if prior_path.exists():
        prior = {row["url"]: row for row in json.loads(prior_path.read_text())["locations"] if row["verified"]}
    results = [prior[url] for url in sorted(urls) if url in prior]
    with concurrent.futures.ThreadPoolExecutor(max_workers=12) as executor:
        for result in executor.map(check, sorted(urls - prior.keys())):
            results.append(result)
    results.sort(key=lambda row: row["url"])
    output = {"schemaVersion": 1, "networkRequestsAreSourceChecksOnly": True,
              "verified": sum(row["verified"] for row in results), "total": len(results), "locations": results}
    (ROOT / "source/source-location-availability.json").write_text(json.dumps(output, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"verified": output["verified"], "total": output["total"],
                      "failed": [row for row in results if not row["verified"]]}, indent=2))


if __name__ == "__main__":
    main()
