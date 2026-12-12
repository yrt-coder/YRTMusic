"""Import the exact approved source ZIP from the existing v1.4.1 GitHub draft."""
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import stat
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZipFile

REPO = "yrt-coder/YRTMusic"
BRANCH = "release/v1.4.1-source"
TAG = "v1.4.1"
FILENAME = "YRTMusic-v1.4.1-Source-Staging.zip"


def command(*args, cwd=None):
    return subprocess.check_output(args, cwd=cwd)


def api(path, *options):
    return json.loads(command("gh", "api", *options, f"repos/{REPO}/{path}"))


def checked_path(name):
    p = PurePosixPath(name)
    if (p.is_absolute() or p.as_posix() != name or ":" in name or "\\" in name
            or any(part.lower() in {".", "..", ".git"} for part in p.parts)):
        raise ValueError(f"Unsafe path: {name}")
    return p


def check_draft(draft):
    if not draft["draft"] or draft["tag_name"] != TAG or draft["target_commitish"] != BRANCH:
        raise ValueError("The source archive must belong to the v1.4.1 draft targeting the source branch.")


if os.environ.get("GITHUB_REPOSITORY") != REPO or os.environ.get("GITHUB_REF") != "refs/heads/codex/v1.4.1-release-prep":
    raise ValueError("Unexpected source import workflow context.")

approval = json.loads(Path(".github/release/v1.4.1.source-import.json").read_text(encoding="utf-8"))
release_id, asset_id = approval["draft_id"], approval["asset_id"]
expected_base, expected_sha256 = approval["previous_source_commit"], approval["source_archive_sha256"].lower()
if (not isinstance(release_id, int) or not isinstance(asset_id, int) or release_id <= 0 or asset_id <= 0
        or not re.fullmatch(r"[0-9a-f]{40}", expected_base)
        or not re.fullmatch(r"[0-9a-f]{64}", expected_sha256)):
    raise ValueError("Invalid reviewed import parameters.")

draft = api(f"releases/{release_id}")
check_draft(draft)
assets = [a for a in draft["assets"] if a["id"] == asset_id and a["name"] == FILENAME]
if len(assets) != 1 or assets[0]["state"] != "uploaded" or assets[0]["digest"] != "sha256:" + expected_sha256:
    raise ValueError("The draft asset metadata does not match the reviewed source archive.")

candidate = Path("candidate-source").resolve()
if candidate.parent != Path(os.environ["GITHUB_WORKSPACE"]).resolve() or not (candidate / ".git").is_dir():
    raise ValueError("Unexpected source checkout path.")
if command("git", "rev-parse", "HEAD", cwd=candidate).decode().strip() != expected_base:
    raise ValueError("The source branch advanced. Reconfirm its current commit before import.")

with TemporaryDirectory() as tmp:
    archive = Path(tmp) / FILENAME
    subprocess.run([
        "curl", "--fail", "--silent", "--show-error", "--location", "--proto", "=https", "--proto-redir", "=https",
        "--max-time", "120", "-H", f"Authorization: Bearer {os.environ['GH_TOKEN']}",
        "-H", "Accept: application/octet-stream", "--output", str(archive),
        f"https://api.github.com/repos/{REPO}/releases/assets/{asset_id}",
    ], check=True)
    with archive.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != expected_sha256:
            raise ValueError("The downloaded staging ZIP digest is incorrect.")
    with ZipFile(archive) as z:
        files = {}
        for entry in z.infolist():
            if entry.is_dir():
                continue
            name = entry.filename
            path = checked_path(name)
            if ((entry.external_attr >> 16 and stat.S_ISLNK(entry.external_attr >> 16))
                    or path.parts[0].lower() in {"data", ".cache", "outputs", "build", ".github"}
                    or any(x.lower() in {"chrome-profile", "audio-profile", ".cache"} for x in path.parts)
                    or path.suffix.lower() in {".pfx", ".p12", ".key", ".exe"}
                    or (len(path.parts) == 1 and re.match(r"YRTMusic-v.*\.zip$", name, re.I))
                    or entry.file_size > 100 * 1024 * 1024 or name.casefold() in files):
                raise ValueError(f"Unexpected source entry: {name}")
            files[name.casefold()] = entry
        if len(files) != approval["source_file_count"] or sum(x.file_size for x in files.values()) > 150 * 1024 * 1024:
            raise ValueError("The reviewed source archive inventory does not match.")
        metadata = json.loads(z.read("release.json").decode("utf-8-sig"))
        history = json.loads(z.read("assets/ChangeLog.json").decode("utf-8-sig"))
        if (metadata["display_version"] != "1.4.1" or history["currentVersion"] != "1.4.1"
                or history["author"] != "YRT-GPT"
                or history["releaseDate"] != approval["release_date_shanghai"]
                or metadata["release_date"] != approval["release_date_shanghai"]
                or b"NavigateGequhaiWithRecoveryAsync" not in z.read("src/Core.cs")
                or "src/gequhaisearchsnapshotcache.cs" not in files):
            raise ValueError("The archive is not the reviewed dated v1.4.1 source.")

        old_files = command("git", "ls-files", "-z", cwd=candidate).decode("utf-8").split("\0")
        for old in filter(None, old_files):
            p = candidate / checked_path(old)
            if candidate not in p.resolve().parents:
                raise ValueError("An existing tracked entry escapes the source checkout.")
            p.unlink()
        for entry in files.values():
            target = candidate / checked_path(entry.filename)
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(z.read(entry))
        command("git", "-c", "core.autocrlf=false", "add", "-f", "-A", "--", ".", cwd=candidate)
        names = command("git", "ls-files", "-z", cwd=candidate).decode("utf-8").split("\0")
        if set(filter(None, names)) != {a.filename for a in files.values()}:
            raise ValueError("The staged Git tree does not exactly match the reviewed source archive.")
        command("git", "-c", "user.name=YRT-GPT", "-c", "user.email=yrt-coder@users.noreply.github.com",
                "commit", "-m", "Stage reviewed YRT Music v1.4.1 source for release", cwd=candidate)

source_commit = command("git", "rev-parse", "HEAD", cwd=candidate).decode().strip()
subprocess.run(["git", "push", "origin", f"HEAD:refs/heads/{BRANCH}"], cwd=candidate, check=True)
if api(f"git/ref/heads/{BRANCH}")["object"]["sha"] != source_commit:
    raise ValueError("The pushed source commit was not verified.")
draft = api(f"releases/{release_id}")
check_draft(draft)
if any(a["id"] == asset_id and a["name"] == FILENAME and a["digest"] == "sha256:" + expected_sha256
       for a in draft["assets"]):
    subprocess.run(["gh", "api", "--method", "DELETE", f"repos/{REPO}/releases/assets/{asset_id}"], check=True)
print("Verified v1.4.1 source commit: " + source_commit)
