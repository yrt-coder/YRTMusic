Reviewed YouTube component bootstrap for Windows x64

Files under staging are private build/download cache, not product source or the
runtime payload. Only payload/Components/YouTube is the prepared runtime folder.

Prepare with the exact pinned downloads:
  powershell -NoProfile -File .\Prepare-YouTubeComponent.ps1

Reuse an already verified official yt-dlp copy without moving the original:
  powershell -NoProfile -File .\Prepare-YouTubeComponent.ps1 -ReuseYtDlp <path>

Rebuild from the reviewed local cache without network access:
  powershell -NoProfile -File .\Prepare-YouTubeComponent.ps1 -Offline

Add -VerifyRuntime for offline version checks after all four tools are verified.
Destination defaults to ../payload/Components/YouTube. An explicit -Destination
must name a dedicated Components\YouTube folder. Existing identical files are
accepted; conflicting files are never overwritten or deleted.

Every downloaded archive has a fixed HTTPS release URL, exact size and SHA-256
in downloads.lock.json. ZIP paths, duplicate paths, expansion size, device names,
special entries and directory reparse points are checked before extraction.
Extracted executable hashes are checked against component-manifest.json before
copying. No remote installer scripts, cookies, credentials, proxy changes, TLS
verification overrides or automatic updaters are used.

component-manifest.json is a stable UTF-8 file. Its exact byte SHA-256 is the
value the C# verifier must pin. Do not reformat it after freezing that digest.
package-files.json separately lists every approved runtime vendor file, including
the core manifest, licenses and source material. The whitelist excludes itself
to avoid a hash cycle and is copied explicitly; its hash belongs in the outer
application package inventory. Private staging data is never part of this list.

The selected source-access route is network source. See
../source/SourceLocations.md and ../source/source-access-inventory.json for
reviewed exact source locations, recipe/hash-lock pins and recursive retrieval
directions. Some source archives are included locally; that local set is not a
complete offline archive bundle. Preserve the source-access directions and the
distributor's availability obligations described in ../licenses/SOURCE-STATUS.json.
