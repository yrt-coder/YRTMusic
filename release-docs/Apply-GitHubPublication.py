"""Record an already-published GitHub release in the embedded changelog."""
import argparse
from datetime import datetime, timezone
import json
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("release", type=Path)
    parser.add_argument("changelog", type=Path)
    args = parser.parse_args()
    release = json.loads(args.release.read_text(encoding="utf-8-sig"))
    history = json.loads(args.changelog.read_text(encoding="utf-8-sig"))
    tag = "v" + history["currentVersion"]
    staging_tag = "v1.4.0-publication-staging-20261127"
    if (release["tag_name"] not in (tag, staging_tag) or
            release["draft"] is not False or
            (release["prerelease"] is not False and release["tag_name"] != staging_tag) or
            release["html_url"] != "https://github.com/yrt-coder/YRTMusic/releases/tag/" + release["tag_name"] or
            type(release["id"]) is not int or release["id"] <= 0):
        raise ValueError("The GitHub response does not identify the expected formal release.")
    timestamp = release["published_at"]
    published = datetime.strptime(timestamp, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    if published > datetime.now(timezone.utc):
        raise ValueError("The publication timestamp is in the future.")
    from datetime import timedelta
    day = published.astimezone(timezone(timedelta(hours=8))).date().isoformat()
    current, = [row for row in history["entries"] if row["version"] == history["currentVersion"]]
    if history["publicationStatus"] == "published" and (
            current["publishedAtUtc"], current["githubReleaseId"], history["releaseDate"]) != (
            timestamp, release["id"], day):
        raise ValueError("Existing publication metadata cannot be replaced with a different release identity or date.")
    history["publicationStatus"] = "published"
    history["releaseDate"] = day
    current.update(date=day, status="published", publishedAtUtc=timestamp,
                   githubReleaseId=release["id"], source="https://github.com/yrt-coder/YRTMusic/releases/tag/" + tag)
    args.changelog.write_text(json.dumps(history, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"releaseId": release["id"], "publishedAtUtc": timestamp, "releaseDate": day}))


if __name__ == "__main__":
    main()
