# Release dates

The root `release.json` records the matching GitHub Release's actual `published_at`. Convert that timestamp to `Asia/Shanghai` for the public date and derive the application's embedded `assets/ChangeLog.json` from the same record. See [the release policy](docs/ReleasePolicy.md).

Use the actual date in About, version history, README, Release notes and the packaged instructions. Preserve prior Release IDs and publication timestamps. Build, signature and verification timestamps reflect when those actions took place.
