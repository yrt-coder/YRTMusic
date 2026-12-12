"""Verify and reassemble the two approved v1.4.1 binaries in a private release draft."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time


REPOSITORY = "yrt-coder/YRTMusic"
BRANCH = "refs/heads/codex/v1.4.1-release-prep"
SOURCE_BRANCH = "release/v1.4.1-source"
SOURCE_SHA = "677cec50047edaa0546a79e595a2e81589927b31"
DRAFT_ID = 479522029
TAG = "v1.4.1"
PART_LIMIT = 32 * 1024 * 1024
INITIAL_STARTERS = {870423153, 870444838}
KNOWN_GENERATED = {"YRTMusic-v1.4.1-Source.zip", "SHA256SUMS.txt"}
BASE_URL = "https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/YRTMusic-v1.4.0-x64.zip"
BASE_SHA = "cb9f7a97ee43df2d69d2ad1b6b3366aab6576df636071d8b711c980ba0840aae"
RECOVERY = {
    "Portable": (
        "Recover-Portable.py", 799021,
        "1ab8c05d6e864fea66cd343a07a5a7a67b823d253f91aa4809f4cbc161fa1152",
    ),
    "Setup": (
        "Recover-Setup.py", 2703837,
        "c88edefcff2a92417f2222b2bad6d41408779ea249feb8e3be3554716362295c",
    ),
}
DISCARDABLE = {f"YRTMusic-v1.4.1-Setup-part-{index:03d}.bin" for index in range(1, 5)}
APPROVED = {
    "YRTMusic-Setup-v1.4.1-x64.exe": (
        "Setup", "c59dda6527e0c25c94b904b624904c09d8cca9190b1f2fa04a7462d29602ce98",
    ),
    "YRTMusic-v1.4.1-x64.zip": (
        "Portable", "7cff9317ea3a955abe8ad6bd2c1e36f501dca44a4d1d2ef51441f077dda8a63b",
    ),
}
RELEASE = f"repos/{REPOSITORY}/releases/{DRAFT_ID}"
ASSETS = f"repos/{REPOSITORY}/releases/assets"


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def parsed_sha(value):
    require(isinstance(value, str) and re.fullmatch(r"[a-fA-F0-9]{64}", value),
            "Every SHA-256 must contain 64 hexadecimal digits.")
    return value.lower()


def parse_parts(container, prefix):
    parts = container["chunks"]
    require(isinstance(parts, list) and parts, f"The approved chunk list is missing for {prefix}.")
    total = 0
    for index, part in enumerate(parts, 1):
        name = f"{prefix}-part-{index:03d}.bin"
        require(part["name"] == name, f"Expected contiguous chunk: {name}")
        require(type(part["bytes"]) is int and 0 < part["bytes"] <= PART_LIMIT,
                f"Chunk size is invalid for {name}.")
        part["sha256"] = parsed_sha(part["sha256"])
        total += part["bytes"]
    require(total == container["bytes"], f"Chunk lengths do not match {container['name']}.")


def staged_items(item):
    if "chunks" in item:
        return item["chunks"]
    recovery = item["recovery"]
    return recovery.get("chunks", [recovery])


def parse_marker(path):
    marker = json.loads(path.read_text(encoding="utf-8-sig"))
    require(marker["draft_id"] == DRAFT_ID, "This job is pinned to one draft ID.")
    files = marker["files"]
    require(isinstance(files, list) and len(files) == len(APPROVED)
            and {item["name"] for item in files} == set(APPROVED),
            "The marker must describe both approved binaries exactly once.")
    starters = marker.get("starter_asset_ids", [])
    require(isinstance(starters, list) and all(type(x) is int and x > 0 for x in starters),
            "starter_asset_ids must be an array of observed positive asset IDs.")
    for item in files:
        family, expected = APPROVED[item["name"]]
        item["sha256"] = parsed_sha(item["sha256"])
        require(item["sha256"] == expected, f"Unapproved artifact hash: {item['name']}")
        require(type(item["bytes"]) is int and 0 < item["bytes"] < 2**31,
                f"The artifact size is invalid for {item['name']}.")
        prefix = f"YRTMusic-v1.4.1-{family}"
        require(("chunks" in item) != ("recovery" in item),
                f"Specify exactly one staging method for {item['name']}.")
        if "chunks" in item:
            parse_parts(item, prefix)
        else:
            recovery = item["recovery"]
            _, approved_size, approved_sha = RECOVERY[family]
            recovery["sha256"] = parsed_sha(recovery["sha256"])
            require(recovery["name"] == f"{prefix}-Recovery.zip"
                    and type(recovery["bytes"]) is int and recovery["bytes"] == approved_size
                    and recovery["sha256"] == approved_sha,
                    f"Unapproved recovery capsule: {recovery['name']}")
            if "chunks" in recovery:
                parse_parts(recovery, f"{prefix}-Recovery")
    discard = marker.get("discard_assets", [])
    require(isinstance(discard, list) and all(
            entry["name"] in DISCARDABLE and type(entry["id"]) is int and entry["id"] > 0
            for entry in discard), "Discard entries must explicitly identify prior Setup chunks.")
    discarded = {entry["name"]: entry["id"] for entry in discard}
    require(len(discarded) == len(discard) == len(set(discarded.values())),
            "Discard entries must have distinct names and IDs.")
    stages = [part["name"] for item in files for part in staged_items(item)]
    require(not set(stages).intersection(discarded), "A required staging asset cannot be discarded.")
    return files, INITIAL_STARTERS | set(starters), discarded


def gh(*args):
    result = subprocess.run(["gh", "api", *args], check=True, capture_output=True)
    return json.loads(result.stdout) if result.stdout else None


def assert_draft():
    draft = gh(RELEASE)
    require(draft["id"] == DRAFT_ID and draft["draft"] and draft["tag_name"] == TAG
            and draft["target_commitish"] in {SOURCE_BRANCH, SOURCE_SHA},
            "The release draft, tag or target does not match the approved candidate.")


def inventory():
    assert_draft()
    entries = []
    for page in range(1, 5):
        batch = gh(f"{RELEASE}/assets?per_page=100&page={page}")
        entries.extend(batch)
        if len(batch) < 100:
            break
    else:
        raise RuntimeError("Unexpected draft asset count.")
    by_name = {}
    for asset in entries:
        require(asset["name"] not in by_name, f"Duplicate draft asset name: {asset['name']}")
        by_name[asset["name"]] = asset
    return by_name


def matches(asset, item):
    return asset is not None and asset["state"] == "uploaded" and asset["size"] == item["bytes"] \
        and (asset.get("digest") or "").lower() == "sha256:" + item["sha256"]


def curl(*args):
    # Supply authentication through stdin so errors cannot echo credentials in the command.
    header = json.dumps("Authorization: Bearer " + os.environ["GH_TOKEN"])
    config = ("header = " + header + "\n").encode("utf-8")
    return subprocess.run(
        ["curl", "--config", "-", "--fail", "--silent", "--show-error", "--proto", "=https",
         "--connect-timeout", "30", "--header", "X-GitHub-Api-Version: 2022-11-28", *args],
        input=config, check=False,
    ).returncode


def download_chunk(asset, path):
    status = curl(
        "--location", "--proto-redir", "=https", "--retry", "3",
        "--retry-all-errors", "--max-time", "240", "--header", "Accept: application/octet-stream",
        "--output", str(path), f"https://api.github.com/{ASSETS}/{asset['id']}",
    )
    require(status == 0, f"Unable to download staged chunk {asset['name']}; curl exit {status}.")


def verify_file(path, item):
    with path.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    require(path.stat().st_size == item["bytes"] and digest == item["sha256"],
            f"Verified bytes do not match {item['name']}.")


def fetch_base(directory):
    base = directory / "YRTMusic-v1.4.0-x64.zip"
    if not base.exists():
        subprocess.run(
            ["curl", "--fail", "--silent", "--show-error", "--location", "--proto", "=https",
             "--proto-redir", "=https", "--connect-timeout", "30", "--max-time", "600",
             "--retry", "3", "--retry-all-errors", "--output", str(base), BASE_URL], check=True,
        )
        with base.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        require(digest == BASE_SHA, "The official v1.4.0 portable base did not match.")
    return base


def recover(item, assets, directory):
    family, _ = APPROVED[item["name"]]
    capsule = item["recovery"]
    if "chunks" in capsule:
        capsule_path = assemble(capsule, assets, directory)
    else:
        asset = assets.get(capsule["name"])
        require(matches(asset, capsule), f"Missing, incomplete or wrong capsule: {capsule['name']}")
        capsule_path = directory / capsule["name"]
        download_chunk(asset, capsule_path)
        verify_file(capsule_path, capsule)
    decoder = Path(__file__).with_name(RECOVERY[family][0])
    output = directory / item["name"]
    subprocess.run([sys.executable, str(decoder), str(fetch_base(directory)),
                    str(capsule_path), str(output)], check=True)
    verify_file(output, item)
    return output


def assemble(item, assets, directory):
    output = directory / item["name"]
    complete = hashlib.sha256()
    with output.open("wb") as destination:
        for part in item["chunks"]:
            asset = assets.get(part["name"])
            require(matches(asset, part), f"Missing, incomplete or wrong chunk: {part['name']}")
            temporary = directory / part["name"]
            download_chunk(asset, temporary)
            digest = hashlib.sha256()
            size = 0
            with temporary.open("rb") as incoming:
                while block := incoming.read(1024 * 1024):
                    digest.update(block)
                    complete.update(block)
                    destination.write(block)
                    size += len(block)
            require(size == part["bytes"] and digest.hexdigest() == part["sha256"],
                    f"Downloaded bytes do not match {part['name']}.")
            temporary.unlink()
    require(output.stat().st_size == item["bytes"] and complete.hexdigest() == item["sha256"],
            f"Combined bytes do not match {item['name']}.")
    print(f"Verified assembled {item['name']} ({item['bytes']} bytes).", flush=True)
    return output


def approved_starter(asset, item, starters):
    return asset["name"] == item["name"] and asset["state"] == "starter" and asset["id"] in starters


def upload(item, output, starters):
    asset = inventory().get(item["name"])
    if matches(asset, item):
        print(f"Preserved verified draft binary {item['name']}.", flush=True)
        return
    if asset:
        require(approved_starter(asset, item, starters),
                f"Unapproved original asset collision: {item['name']} ID {asset['id']}.")
        gh("--method", "DELETE", f"{ASSETS}/{asset['id']}")
    mime = "application/zip" if item["name"].endswith(".zip") else "application/octet-stream"
    url = f"https://uploads.github.com/repos/{REPOSITORY}/releases/{DRAFT_ID}/assets?name={item['name']}"
    status = curl(
        "--max-time", "900", "--request", "POST", "--header", f"Content-Type: {mime}",
        "--data-binary", "@" + str(output), "--output", os.devnull, url,
    )
    for _ in range(6):
        uploaded = inventory().get(item["name"])
        if matches(uploaded, item):
            print(f"Uploaded and verified {item['name']}.", flush=True)
            return
        time.sleep(5)
    observed = f"{uploaded['id']} ({uploaded['state']})" if uploaded else "missing"
    raise RuntimeError(f"Upload did not produce the approved binary {item['name']}; "
                       f"curl exit {status}, draft asset {observed}. Chunks were retained.")


def run(marker_path):
    files, starters, discarded = parse_marker(marker_path)
    require(os.environ.get("GITHUB_REPOSITORY") == REPOSITORY
            and os.environ.get("GITHUB_REF") == BRANCH and os.environ.get("GH_TOKEN"),
            "Use the approved GitHub Actions job on the preparation branch.")
    head = gh(f"repos/{REPOSITORY}/git/ref/heads/{SOURCE_BRANCH}")
    require(head["object"]["sha"] == SOURCE_SHA, "The reviewed source branch has moved.")
    assets = inventory()
    parts = [part for item in files for part in staged_items(item)]
    allowed = set(APPROVED) | KNOWN_GENERATED | {part["name"] for part in parts} | discarded.keys()
    require(set(assets) <= allowed, "The draft contains an unexpected asset; nothing was deleted.")

    with tempfile.TemporaryDirectory(prefix="yrt-v141-reassembly-") as temporary:
        directory = Path(temporary)
        outputs = {}
        for item in files:
            asset = assets.get(item["name"])
            if matches(asset, item):
                continue
            if asset:
                require(approved_starter(asset, item, starters),
                        f"Unapproved original asset collision: {item['name']} ID {asset['id']}.")
            build = recover if "recovery" in item else assemble
            outputs[item["name"]] = build(item, assets, directory)
        # Verify both complete binaries locally or as exact, already-uploaded Release assets before deletion.
        for item in files:
            if item["name"] in outputs:
                upload(item, outputs[item["name"]], starters)

    finished = inventory()
    require(all(matches(finished.get(item["name"]), item) for item in files),
            "Both complete signed assets must be verified before removing staging chunks.")
    cleanup = []
    for part in parts:
        asset = finished.get(part["name"])
        if asset is not None:
            require(matches(asset, part), f"Refusing to remove a changed staging chunk: {part['name']}")
            cleanup.append(asset)
    for name, asset_id in discarded.items():
        asset = finished.get(name)
        if asset is not None:
            require(asset["id"] == asset_id and asset["state"] in {"uploaded", "starter"},
                    f"Refusing to remove a replacement stage asset: {name}")
            cleanup.append(asset)
    for asset in cleanup:
        gh("--method", "DELETE", f"{ASSETS}/{asset['id']}")
    final = inventory()
    require(all(matches(final.get(item["name"]), item) for item in files)
            and set(final) <= set(APPROVED) | KNOWN_GENERATED,
            "The final draft attachments are incomplete or contain unexpected files.")
    print(f"Draft {DRAFT_ID} contains both approved x64 binaries and no staging chunks. "
          "The release remains a draft.", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--validate-marker", action="store_true")
    parser.add_argument("marker", type=Path)
    args = parser.parse_args()
    if args.validate_marker:
        files, _, _ = parse_marker(args.marker)
        print(f"Manifest describes {len(files)} approved binaries.")
    else:
        run(args.marker)


if __name__ == "__main__":
    main()
