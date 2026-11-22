"""Assemble reviewed network-source evidence, without changing the core manifest."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CORE_SHA256 = "C5722736EF272FA33B14E7B512836426FAE3360D743E3123FBBFCBC440CFB29C"


def read(name):
    return json.loads((ROOT / name).read_text(encoding="utf-8-sig"))


def write(name, value):
    (ROOT / name).write_text(json.dumps(value, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def main():
    if hashlib.sha256((ROOT / "component-manifest.json").read_bytes()).hexdigest().upper() != CORE_SHA256:
        raise ValueError("Frozen core manifest changed")
    availability = read("source/source-location-availability.json")
    if availability["verified"] != availability["total"]:
        raise ValueError("Unverified source locations remain")
    available = {row["url"]: row for row in availability["locations"]}
    components = []

    def add(identifier, version, evidence, sources, **extra):
        locations = []
        for url, revision in sources:
            verified = available[url]
            if not verified["verified"] or not 200 <= verified["httpStatus"] < 300:
                raise ValueError("Unverified source locator: " + url)
            locations.append({"url": url, "revision": revision,
                              "availability": {"verified": True, "status": verified["httpStatus"],
                                               "verificationMethod": verified["method"],
                                               "checkedUrl": verified["checkedUrl"]}})
        components.append({"id": identifier, "observedVersion": version, "versionEvidence": evidence,
                           "sourceLocations": locations, "gaps": [], **extra})

    add("yt-dlp", "2026.10.26", "Official executable offline debug; matching release tarball yt_dlp/version.py embeds RELEASE_GIT_HEAD c91f8de0bfb3577894abad716eaaa01659e6bd14.",
        [("https://github.com/yt-dlp/yt-dlp/releases/download/2026.10.26/yt-dlp.tar.gz", "c91f8de0bfb3577894abad716eaaa01659e6bd14")],
        binarySha256="F5389D3698ECDE4EF06F4E6B1CE0294FE9AC1396228C8990B8D3416D6D177A7D",
        sourceArchiveSha256="21F942D258D25CC4E60B4982A25C423460F0BEBB835F38E6DFD1FCB140087F95",
        releaseTagCommit="f264a6cbd1f630894da0f368df00f8aae50140e0")
    add("deno", "2.9.8", "Checksum-verified executable --version output.",
        [("https://github.com/denoland/deno/archive/v2.9.8.tar.gz", "v2.9.8")])
    for identifier in ("ffmpeg", "ffprobe"):
        add(identifier, "n9.0.2-39-g7adfbe40dc-20261031", "Checksum-verified executable -version output and exact official build release.",
            [("https://github.com/FFmpeg/FFmpeg/archive/7adfbe40dcde598f93a6963d2f7b22cd75202ccc.tar.gz", "7adfbe40dcde598f93a6963d2f7b22cd75202ccc"),
             ("https://github.com/BtbN/FFmpeg-Builds/archive/5031c6f1082414e53688d39e521849905071070d.tar.gz", "5031c6f1082414e53688d39e521849905071070d")])
    add("cpython", "3.14.10", "Official yt-dlp executable offline debug reports CPython3.14.10; exact source release includes PCbuild dependency source pins.",
        [("https://github.com/python/cpython/archive/v3.14.10.tar.gz", "v3.14.10")])

    ff = read("source/ffmpeg-source-inventory.json")
    grouped = {}
    for item in ff["selectedBuildScriptsIncludingDeclaredTransitiveDependencies"]:
        if not item["sourceUrl"]:
            continue  # Three orchestration helpers are covered by the exact build-repository source above.
        key = item["repo"], item["revision"]
        grouped.setdefault(key, []).append(item)
    for (_, revision), recipes in sorted(grouped.items()):
        first = recipes[0]
        add("ffmpeg-dependency:" + first["id"], revision,
            "Source revision observed in the exact official release build recipe; not an independently reported runtime semantic version. Conservative dependency closure can include unused conditional/platform recipes.",
            [(first["sourceUrl"], revision)],
            originalRepository=first["repo"], buildScripts=[row["buildScriptUrl"] for row in recipes],
            nestedSourceMechanisms=sorted({value for row in recipes for value in row["nestedSourceMechanisms"]}))
    pypi = read("source/yt-dlp-pypi-source-locations.json")
    hidden = read("source/yt-dlp-hidden-build-source-locations.json")
    windows_lock = (ROOT / "source/yt-dlp-Windows-requirements/curl-cffi.txt").read_text()
    for item in pypi + hidden:
        version = item.get("observedVersion", item.get("version"))
        archives = item["sourceArchives"]
        for archive in archives:
            if archive["sha256"].lower() not in windows_lock.lower():
                raise ValueError("sdist digest is not in the official hash-locked release build: " + item["name"])
        add("yt-dlp-package:" + item["name"], version, item["versionEvidence"],
            [(archive["url"], version) for archive in archives],
            observedFromExecutable=item in pypi,
            sourceArchives=archives,
            officialBuildLock="source/yt-dlp-Windows-requirements/curl-cffi.txt")
    for item in read("source/ejs-npm-source-locations.json"):
        add("ejs-package:" + item["name"], item["version"], item["versionEvidence"],
            [(item["url"], item["version"])], integrity=item["integrity"])
    for item in read("source/extra-source-locations.json"):
        add(item["id"], item["version"], item["versionEvidence"], [(item["url"], item["revision"])])
    recursive = [
        "For each Git source, clone its stated repository, check out the fixed revision, and initialize recursive submodules at recorded Git object IDs. Archive downloads alone do not include Git submodules.",
        "Follow the pinned BtbN ffbuild_dockerdl/build functions, including their patches. For Cargo-based projects, retain Cargo.lock and run cargo vendor --locked to retrieve the exact registry checksums and Git revisions from those lock files.",
        "Deno's exact v2.9.8 Cargo.lock and source tree provide its registry/Git dependency pins and build scripts, including the V8/rusty_v8 source/build retrieval logic. Preserve each dependency's notices.",
        "Use CPython v3.14.10 PCbuild/get_externals.bat, python.props and get_external.py source-dependency refs; the corresponding cpython-source-deps source archives are listed separately.",
        "Use the exact curl-impersonate2.3.1 source/build scripts and curl-8_23_0 source with the recorded patches; do not substitute an unpatched generic curl build.",
    ]
    result = {"schemaVersion": 1, "accessMode": "network-source", "reviewDate": "2026-10-31",
              "verifiedSourceLocationsComplete": True, "allSourceArchivesBundled": False,
              "completeCorrespondingSourceLocal": False, "reproducibleBuildVerified": False,
              "verificationScope": "Identified source-provider locations, exact release recipe/hash-lock pins and recursive lock/submodule retrieval directions for this component. This is source-access evidence, not a legal-compliance certification or proof of bit-for-bit reproducibility.",
              "coreManifestSha256": CORE_SHA256,
              "availability": {"verifiedLocations": availability["verified"], "totalLocations": availability["total"],
                               "report": "source/source-location-availability.json"},
              "components": components,
              "recursiveDependencyDirections": recursive,
              "gnuLibiconvProof": read("source/GNU-libiconv-source-proof.json"),
              "ffmpegConfiguration": {"enabledFlags": len(ff["enabledFlagMappings"]),
                                      "unmappedExternalFlags": [row["flag"] for row in ff["enabledFlagMappings"] if row["status"] == "unmapped"],
                                      "recipeClosureScripts": len(ff["selectedBuildScriptsIncludingDeclaredTransitiveDependencies"]),
                                      "inventory": "source/ffmpeg-source-inventory.json",
                                      "actualBinaryConfiguration": "licenses/ffmpeg-build-information.txt"},
              "outstanding": [],
              "ongoingDistributorObligations": [
                  "Place clear SourceLocations directions next to each public binary download at no further charge.",
                  "Maintain equivalent source availability for the required period; mirror the exact sources if an upstream provider ceases to offer them.",
                  "Preserve the applicable copyright/license notices, patches, build and relink information; do not restrict the licenses' modification/reverse-engineering rights."]}
    write("source/source-access-inventory.json", result)

    lines = ["# Exact source locations for the YouTube component", "",
             "Reviewed 2026-10-31. The selected distribution route is **network source**. Some exact source archives are included locally; the remaining source-provider locations and fixed revisions are listed below. Local archives are not represented as a complete offline source bundle.", "",
             "The reviewed source-access inventory covers the identified projects, official release build inputs, and recursive dependency retrieval directions. It does not certify legal compliance or a bit-for-bit reproducible build. Observed executable versions are distinguished from exact upstream build-recipe pins.", "",
             "GNU GPLv3 section 6(d) permits source on another server with equivalent copying facilities when clear directions accompany the binary download. Recipients need not copy all source into the installer. The distributor remains responsible for availability and must not charge extra for that source access. [GPLv3 section 6](https://www.gnu.org/licenses/gpl-3.0.en.html#section6).", "",
             "LGPLv3 section 4(d)(0) refers to GPL section 6 for conveying the source/application material needed to recombine or relink a covered combined work. The fixed FFmpeg source, external source pins, patches and build recipes support rebuilding the selected static command-line tool. [LGPLv3 section 4](https://www.gnu.org/licenses/lgpl-3.0.en.html#section4).", "",
             "**Directions to publish beside the installer:** Download the matching sources using this document and `source-access-inventory.json`. Exact sources and build inputs are available without an additional charge from the listed providers. The publisher of the binary remains responsible for keeping the required source available and must provide a replacement source location if an upstream location disappears.", "",
             "The official yt-dlp release tarball embeds release-head c91f8de0bfb3577894abad716eaaa01659e6bd14; its release tag resolves to f264a6cbd1f630894da0f368df00f8aae50140e0. Both identities were checked and are recorded, rather than treating the expected difference as a wrong binary.", "",
             "All 124 reviewed provider URLs passed an unauthenticated HTTPS availability check using normal TLS. GNU libiconv additionally passed a bounded credential-free `git ls-remote` check returning the exact fixed commit. Only the official GNU effective server is used; no third-party libiconv mirror is part of this distribution.", "",
             "## Recursive source retrieval", ""]
    lines += [f"{i}. {text}" for i, text in enumerate(recursive, 1)]
    lines += ["", "## Project and dependency locations", "",
              "FFmpeg's 63 enabled flags were mapped to 59 configure recipes and four built-in/toolchain features, with zero unmapped external flags. The conservative 95-script dependency closure also includes conditional/platform recipes; their presence here does not claim that every such library was linked into the Windows executable.", "",
              "| Component | Observed version or exact recipe source revision | Source |", "|---|---|---|"]
    for component in components:
        links = "; ".join(f"[source]({location['url']}) (`{location['revision']}`)" for location in component["sourceLocations"])
        lines.append(f"| {component['id']} | `{component['observedVersion']}` | {links} |")
    pypi_bytes = sum(archive["bytes"] for row in pypi + hidden for archive in row["sourceArchives"])
    lines += ["", "## Size and evidence", "",
              f"The 13 observed or hash-locked Python package source archives total **{pypi_bytes:,} bytes** according to official PyPI metadata. The three source archives already included locally total **23,467,479 bytes**. These measured figures are not an estimate for every FFmpeg/Rust/submodule source archive; that larger total was not downloaded or measured. The network route avoids requiring every archive inside a 2 GB installer.", "",
              "`source-access-inventory.json` is the machine-readable reviewed result. `source-location-availability.json` records provider checks. `ffmpeg-source-inventory.json` preserves feature-to-recipe mappings and exact refs. `yt-dlp-Windows-requirements/` preserves the official release's hash locks, so hidden-package build inputs are not mislabeled as independent runtime observations.", "",
              "The official yt-dlp embedded THIRD_PARTY_LICENSES file and collected top-level license texts are retained under `licenses/`. Embedded dependencies keep their own licenses; the Deno project's MIT license does not relicense all embedded dependencies. Retain the notices and build/relink material supplied with the exact source distributions when redistributing them.", ""]
    (ROOT / "source/SourceLocations.md").write_text("\n".join(lines), encoding="utf-8")
    write("licenses/SOURCE-STATUS.json", {
        "schemaVersion": 1,
        "status": "verified-network-source-locations-with-partial-local-archives",
        "accessMode": "network-source",
        "verifiedSourceLocationsComplete": True,
        "allSourceArchivesBundled": False,
        "completeCorrespondingSource": False,
        "completeCorrespondingSourceMeaning": "Whether all corresponding source archives are physically included locally; false does not reject the selected network-source route.",
        "sourceAccessInventory": "source/source-access-inventory.json",
        "sourceDirections": "source/SourceLocations.md",
        "verifiedProviderLocations": availability["verified"],
        "verificationScope": result["verificationScope"],
        "reproducibleBuildVerified": False,
        "upstreamSourceOfferReissuedByThisProject": False,
        "included": ["Exact yt-dlp release source and full THIRD_PARTY_LICENSES",
                     "Exact FFmpeg source and BtbN build scripts with actual enabled-feature mapping",
                     "Official Windows build workflow/hash locks and CPython external-source metadata",
                     "Top-level GPLv3/LGPLv3/MIT notices and actual FFmpeg runtime license/build reports",
                     "Reviewed network source locations, recursive lock/submodule directions and official GNU exact-commit proof"],
        "ongoingDistributorObligations": result["ongoingDistributorObligations"],
        "outstandingSourceLocationChecks": []})
    print(json.dumps({"components": len(components), "verifiedProviderLocations": len(available),
                      "pythonSdistBytes": pypi_bytes, "networkSourceLocationsComplete": True,
                      "coreManifestUnchanged": hashlib.sha256((ROOT / 'component-manifest.json').read_bytes()).hexdigest().upper() == CORE_SHA256}))


if __name__ == "__main__":
    main()
