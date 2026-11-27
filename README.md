<div align="center">
  <img src="docs/images/logo.png" width="84" height="84" alt="YRT Music logo">
  <h1>YRT Music</h1>
  <p>Play your local library, find music, and watch music videos in one Windows app.</p>
  <p><strong>English</strong> · <a href="README.zh-CN.md">简体中文</a></p>
  <p><strong><a href="https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/YRTMusic-Setup-v1.4.0-x64.exe">Download for Windows x64</a></strong> · <a href="#downloads">All downloads</a> · <a href="CHANGELOG.md">Changelog</a> · <a href="#build-from-source">Build from source</a></p>
</div>

![YRT Music in dark mode, playing a demo track from the local library](docs/images/yrt-music-v1.4.0-hero.webp)

## Downloads

**v1.4.0** · 2026-11-27 (Asia/Shanghai)

| Package | What to use it for |
| --- | --- |
| [Windows x64 installer](https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/YRTMusic-Setup-v1.4.0-x64.exe) | Install for the current Windows user. |
| [Windows x64 portable ZIP](https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/YRTMusic-v1.4.0-x64.zip) | Extract the whole folder, then run **YRTMusic.exe**. |
| [Source archive](https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/YRTMusic-v1.4.0-Source.zip) | Application source, artwork, build scripts, and licenses. |
| [SHA-256 checksums](https://github.com/yrt-coder/YRTMusic/releases/download/v1.4.0/SHA256SUMS.txt) | Verify the downloaded files. |

Requires Windows 10 version 1809 or newer, or Windows 11, with .NET Framework 4.8. See the [v1.4.0 release notes](https://github.com/yrt-coder/YRTMusic/releases/tag/v1.4.0).

## Features

- **Library and playback.** Import local music, edit the playback queue, and keep favorites, listening history, and playlists.
- **Synchronized lyrics.** Follow the current line, reveal its timestamp by hovering, and click a timed line to seek.
- **Online music and videos.** Search supported Gequhai and YouTube sources. Watch eligible YouTube videos with the embedded YouTube controls. When a Gequhai track has no online audio, the app can play its public audition when available.
- **Downloads.** Choose MP3, FLAC, WAV, M4A, AAC, or OGG in Settings. MP3 supports fixed and variable bitrate. Downloads and the playback cache have separate folders.
- **Windows controls.** Use the system tray, playback controls on the taskbar preview, and global shortcuts. Settings has seven sections and follows the selected theme.

![Synchronized lyrics with the current line highlighted](docs/images/yrt-music-v1.4.0-lyrics.webp)

![The seven Settings categories in YRT Music](docs/images/yrt-music-v1.4.0-settings.webp)

## Get started

1. Run the installer or extract the portable ZIP and open **YRTMusic.exe**.
2. Open **Local and downloads** to import music, or choose a source from the search bar.
3. Play a track, then click the cover in the player to open synchronized lyrics when they are available.

## Build from source

On Windows, extract the source archive and the matching portable ZIP. Supply the reviewed Browser and YouTube component directories from the portable ZIP to the build script.

~~~powershell
$components = (Resolve-Path '../portable/Components').Path
powershell.exe -ExecutionPolicy Bypass -File .\build.ps1 -OutputDirectory .\Build -TargetArchitecture x64 -BrowserComponentDirectory "$components\Browser" -YouTubeComponentDirectory "$components\YouTube"
~~~

The example assumes the portable ZIP was extracted into a sibling folder named **portable**. The bundled component manifests and licenses are in its **Components** directory.

## Support and license

Use [GitHub Issues](https://github.com/yrt-coder/YRTMusic/issues) to report a problem. Include the app version and steps to reproduce it.

YRT Music is distributed under the [MIT License](LICENSE). Bundled components retain their respective licenses.
