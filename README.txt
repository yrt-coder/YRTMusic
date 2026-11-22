YRT Music v1.4.0 source | YRT-GPT
Formal publication date 2026-11-22 (Asia/Shanghai).

src contains the complete current application, source adapters, player, cache,
six-format converter, personal library and recoverable file deletion. assets
contains the original Y/music and recycle artwork and the
single ChangeLog.json source used by About/version history. Historical formal
version dates come only from GitHub published_at in Asia/Shanghai; v1.0 was
published on 2026-10-31; v1.1 was published on 2026-11-04. Technical build/signing
timestamps are separate facts.

This delivery targets x64 Windows with .NET Framework 4.8. Run build.ps1 with
-TargetArchitecture x64 and pass the reviewed x64 Components/Browser and
Components/YouTube directories when needed. The delivered Components directory
is two levels above Info/Source and is searched by build.ps1.

AudioFormat.cs, AudioConversionService.cs and AudioMetadata source files implement
MP3/FLAC/WAV/M4A/AAC/OGG export and metadata preservation. The converter reuses a
complete local seekable source via an owned loopback ticket, retains supported
source tags/cover bytes, and fills absent fields only from explicit source data.
It validates the selected audio output before committing the new file. Same-format
export may copy or remux to retain information; it does not refetch cached audio.
WAV/raw AAC tag and picture display varies by player. A format conversion does
not restore audio quality that was absent in the source.

The component manifests identify the shipped media and browser tools and their
source materials. Component build and source-fixture tests are separate from
execution of the final signed application.

Cache uses ordinary audio files without application encryption. Platform cache
leases protect active playback/download; current results may temporarily exceed
the configured capacity before normal LRU cleanup. Settings include a read-only
path, Browse and Open folder. Complete exports are kept separate from cache.

DiagnosticJournal.cs writes bounded, opt-in technical events to separate
Diagnostics and BetaDiagnostics folders. App.Diagnostics.cs adds preview,
export and clearing. The public GitHub Issues action is a fixed browser link.
Use --diagnostics-beta=on with a separate --data-dir for personal local testing.

LibraryStore.cs and LibraryModels.cs persist source-specific likes, the fixed
500-entry deduplicated recent-play list, imported local files and downloaded
files. App.Library.cs keeps those views in the main window. LibraryArtwork.cs
paints the original large selection/heart controls and recycle artwork.
library.json and RecycleBin are user data under the app's selected data directory,
not part of this source tree or an installation payload. File recycling uses
saved operation metadata and verified transfers; restore avoids name collisions.
Only owned recycled payloads may be permanently removed, with UI confirmation
for manual deletion. Retention is 30 days by default, optionally 60/90 days or
Never. Expiration work only runs while the app is running.

browser-component/host contains the complete private browser host source.
youtube-component retains required source preparation/build tools.
The main app and original artwork are MIT licensed. WebView2, yt-dlp, Deno/Node,
FFmpeg and other bundled materials retain their own original licenses. Exact
vendor source archives/directions remain once in Components to avoid duplicate
large archives. A source-access inventory does not claim every dependency
archive is bundled or that a bit-for-bit toolchain rebuild was proven.

installer contains the per-user three-language installer source. Signing tools
use the separately supplied user's existing certificate; no private key is
included. No trusted timestamp, Root/TrustedPublisher import, GitHub publication
or application ZIP is performed by source projection. The installer preserves
settings, library/recycle data, custom cache folders and saved music when
uninstalled. The user must keep any private signing key separately; none is
included here.

Playback and workspace foundation
App.PlayerLayout.cs and PlayerControls.cs implement the sidebar, search/list
layout and bottom player. App.Sequential.cs handles the captured queue,
previous/next and the four playback modes. App.Cache.cs, App.YouTubePlayback.cs
and CachePrefetchCoordinator.cs coordinate foreground audio with background
prefetch. App.Artwork.cs and TrackArtwork*.cs handle source cover artwork and
fallbacks. The Windows file version is 1.4.0.0 and the app displays v1.4.0.

The x64 packaging workflow in release-docs/ReleasePreparation.txt requires the
actual user's UI and function approval for the exact signed app bytes, local
host evidence, an independent source rebuild and a full installer check.

UpdateClient.cs makes only an explicit, anonymous, read-only request to the
public yrt-coder/YRTMusic stable-release endpoint. Numeric versions have up to
four components. A locally newer candidate is identified separately from a
matching public release. The current formal date is never copied from a
different release tag. Checks have bounded time/response limits and support
cancellation. The GitHub release page opens only after an explicit user action;
the application does not download or install its own update.

Lyrics downloads
App.LyricsDownload.cs handles the song menu action and lyrics destination.
LyricsFile.cs writes source-confirmed LRC or TXT without replacing existing
files. The provider code is shared with the independent lyrics test mode.
See Info/Verification for the source samples and fixtures exercised.
