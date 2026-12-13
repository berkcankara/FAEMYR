# Faemyr — Local Music Player

Faemyr is a customizable, local-first music player for Windows, combining high-resolution audio with a modern modular interface and a personal music library. The Windows source is at **1.0.3** (unreleased). The latest published Windows version is **1.0.2**.

Faemyr plays the music files on your computer. Library scanning, artwork, statistics and audio visualization work locally. Optional online lyrics, artist photographs, Wikipedia summaries, cover search, ListenBrainz scrobbling and the update check require an internet connection; each can be left off. The interface is available in English and Turkish. 

Friendly Note: Since none of my friends helped me on trying it on the development (and to this day), I only fixed bugs, and added features that I came across on my own usage and my own PC specs, so if you contact me through berkcankara.iletisim@gmail.com to share any kind of feedbacks, I'll appreciate it!

## Features

- Browse albums and artists, search your collection, and manage queues, playlists and smart playlists.
- A Browse page for genres, years, composers and folders, and a shuffle Play button in the same place on the Albums, Artists, Browse and Favorites pages.
- Group albums and artists by letter; multi-disc albums show separate numbered disc headings in track order.
- Album and playlist pages that scroll as one framed page, with a format badge rimmed in bronze, silver or gold by resolution.
- Artist profiles with photographs, localized Wikipedia biographies, attribution and offline caching.
- Track and album favorites, five-star ratings, library filters, Play next, and M3U/M3U8 playlist import and export.
- Listening statistics (most played tracks, albums and artists by period) and a local radio that keeps playing similar tracks from your library.
- A tag editor for tracks and whole albums. Changes stay inside Faemyr by default, with undo history; writing to files is opt-in. An optional online cover search runs only when you ask.
- ListenBrainz scrobbling with an offline queue; nothing is sent until an account is connected.
- FLAC, ALAC, WAV, AIFF, WavPack and other supported audio formats; detailed metadata and signal-path information.
- Automatic compatible audio output, manual device selection, WASAPI shared/exclusive output, opt-in ASIO and native DSD over ASIO, ReplayGain and high-resolution playback.
- Optional crossfade between albums (gapless and bit-perfect within an album), headphone crossfeed and a sleep timer that fades out without changing your volume.
- Real-time oscilloscope, spectrum analyzer, VU meter and spectrogram, and a fullscreen visualizer with eight scenes that adapts its frame rate to your display.
- Local or optional online lyrics, synchronized scrolling and click-to-seek on timed lyrics, also beside the fullscreen visualizer.
- Fullscreen player with a classic or glass style, resizable mini player, track notifications, keyboard media keys, and Windows taskbar/media controls.
- Modular interface with customizable themes, accent colors, artwork backgrounds, translucent panels and a pure-black OLED theme.
- A searchable settings window, screen reader names, keyboard navigation and Windows high contrast support.
- Settings → Maintenance: update check with one-click, checksum-verified updates (setup and portable), daily backups with restore, a diagnostics package and an error log.

## Screenshots and feature demos

Screenshots and synchronized lyrics were captured in Faemyr 1.0.2 for Windows. The audio visualizer demos use the same release's rendering engine.

![Faemyr album library with modular panels and album artwork backgrounds](docs/media/01-album-library.jpg)

| Album details and waveform previews | Artist library |
| --- | --- |
| [![Album details](docs/media/02-album-details.jpg)](docs/media/02-album-details.jpg) | [![Artists](docs/media/03-artist-library.jpg)](docs/media/03-artist-library.jpg) |
| **Artist profiles** | **Instant library search** |
| [![Artist profile](docs/media/04-artist-profile.jpg)](docs/media/04-artist-profile.jpg) | [![Instant search](docs/media/05-instant-search.jpg)](docs/media/05-instant-search.jpg) |

[Browse the library by genre, year, composer or folder](docs/media/12-browse.jpg).

### Real-time audio visualizers

The oscilloscope, spectrum analyzer, VU meter and spectrogram respond to Benny Benassi's “Satisfaction (Isak Original Extended)”. The demo was rendered offline from the track.

![Four real-time audio visualizer modes](docs/media/visualizers.gif)

The fullscreen visualizer transitions from Tunnel to Kaleidoscope in this demo.

![Fullscreen music visualizer transitioning between two scenes](docs/media/fullscreen-visualizer.gif)

### Fullscreen player and synchronized lyrics

![Synchronized fullscreen lyrics during playback](docs/media/fullscreen-lyrics.gif)

[View the full-resolution fullscreen screenshot](docs/media/07-fullscreen-lyrics.jpg).

### High-resolution audio and customization

| 24-bit / 192 kHz FLAC source metadata and actual output signal path | Colors, themes and module transparency |
| --- | --- |
| [![High-resolution audio details](docs/media/06-hi-res-audio.jpg)](docs/media/06-hi-res-audio.jpg) | [![Appearance settings](docs/media/10-customization.jpg)](docs/media/10-customization.jpg) |

[View automatic and manual audio output settings](docs/media/11-audio-settings.jpg).

### Mini player

<img src="docs/media/09-mini-compact.jpg" alt="Compact mini player" width="350"> <img src="docs/media/08-mini-player.jpg" alt="Expanded mini player with cover artwork" width="400">

The screenshots are examples of the interface; music, album artwork, lyrics and artist images remain the property of their respective rights holders.

## Install on Windows

1. Download `Faemyr-<version>-Windows-x64-Setup.exe` and `SHA256SUMS.txt` from [Releases](https://github.com/berkcankara/FAEMYR/releases).
2. Check the download: in PowerShell, in the download folder, run `Get-FileHash .\Faemyr-<version>-Windows-x64-Setup.exe` and compare the hash with the setup's line in `SHA256SUMS.txt` (letter case does not matter). If they differ, delete the file and download it again.
3. Run the installer and choose the installation directory. The installer is not digitally signed yet, so Windows SmartScreen may show "Windows protected your PC" the first time; choose **More info → Run anyway**.
4. Select the Start menu and desktop shortcut options (both are selected by default).
5. Complete installation and open Faemyr.
6. Select **Settings → Music library → Add folder** to add your music.

From 1.0.2 on, Faemyr installs later versions itself from **Update available** at the top right, and checks each download against `SHA256SUMS.txt` before installing it. From 1.0.3 on, it also requires that list to carry a valid Faemyr release signature (`SHA256SUMS.txt.sig`).

The default location is `AppData\Local\Programs\Faemyr`. Administrator privileges and a separate .NET installation are not required. If you choose a different location, make sure your account can write to it.

When upgrading from Lyra, choose the existing installation directory. Your library, settings and favorites in the `data` folder are preserved; previous shortcuts can open the renamed application. Back up the `data` folder before updating. If switching from portable, copy that folder into the new installation with the player closed.

## Portable edition

1. Download `Faemyr-<version>-Windows-x64-Portable.zip` and `SHA256SUMS.txt` from [Releases](https://github.com/berkcankara/FAEMYR/releases).
2. Check the ZIP with `Get-FileHash` as above before extracting it.
3. Extract the **entire** archive into a writable folder.
4. Open `Faemyr/Faemyr.exe` and add your music folders in Settings. It is not digitally signed yet, so SmartScreen may ask once here too (**More info → Run anyway**).

Keep the executable and its companion files together. Do not run the application directly from inside the ZIP. The required .NET runtime is bundled. The application creates a `data` folder for your library, preferences and cache; preserve it when upgrading.

The current distribution targets Windows 10 version 1809 or newer and Windows 11, x64. Direct compatibility testing on Windows 10 is still pending. Windows media flyout and lock-screen visibility depend on the Windows version and system settings. The macOS version is being developed separately and is not included in this release.

## Build from source

See [Windows updater verification](Tests/README-UpdateIntegration.md) for the integration tests and the steps for upgrading from 1.0.2.

Install the .NET 10 SDK and PowerShell on Windows, then run:

```powershell
./Source/build.ps1
```

The `Source/Faemyr.csproj` project publishes to the `App` directory.

To build the Windows installer and portable ZIP using Inno Setup 7:

```powershell
./Installer/build-installer.ps1 -CompilerPath 'C:\Program Files\Inno Setup 7\ISCC.exe'
```

Packages are written to `.artifacts`. The packaging script excludes personal data, library databases, caches and debugging files. See [CHANGELOG.md](CHANGELOG.md) for release history.

To sign the packages, pass the SHA-1 thumbprint of a code-signing certificate from your certificate store (and optionally the path to `signtool.exe` from the Windows SDK). `Faemyr.exe`, `Faemyr.dll`, the setup and its uninstaller are signed and timestamped, and the script stops if the setup's signature is not valid:

```powershell
./Installer/build-installer.ps1 -CompilerPath '...\ISCC.exe' -SignCertificateThumbprint '<thumbprint>'
```

Release packages also need the update signing key. Faemyr only installs an update whose `SHA256SUMS.txt` is signed by this key. The script signs the list with `Installer/UpdateSigning` and writes `SHA256SUMS.txt.sig` beside it. By default the key is read from `%USERPROFILE%\.faemyr-release\update-signing-key.pem`; pass `-UpdateSigningKey <path>` to use another location. The key never belongs in the repository. Keep an offline backup: if it is lost, installed copies can no longer update themselves, and users have to download the next version by hand. Upload `SHA256SUMS.txt.sig` with the other release assets.

A release is packaged only from committed source. Commit first: the packaging script stops if `Source`, `Installer`, `Icon` or the licence files have uncommitted changes. It exports that commit with `git archive` and publishes the application and the update signer from that export into a new folder under the output directory. Build settings from parent folders (`Directory.Build.*`, `Directory.Packages.props`, `global.json`) never reach them. The script adds the audio tools from `App/tools` (or `-ToolsDirectory`). It never packages an application folder that was built before. `-AppDirectory` is only for test builds. Before it keeps `SHA256SUMS.txt.sig`, the packaged `Faemyr.exe` checks the signature with its own trusted keys (`--verify-update-signature`, through `Installer/Confirm-UpdateSignature.ps1`, with a 60-second limit). If it refuses the release or does not answer in time, the script deletes the signature and stops.

The external command-line tools used during playback belong in `App/tools`: `ffmpeg.exe`, `ffprobe.exe` and `wvunpack.exe`. Those binaries are not committed to the source repository. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for versions, licenses and source references.

FFmpeg is Faemyr's own LGPL, audio-only build. To rebuild it, install [MSYS2](https://www.msys2.org). In an MSYS2 shell, install the toolchain with `pacman -S make diffutils pkgconf mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-nasm mingw-w64-ucrt-x86_64-zlib`. Then download the official source tarball and its signature from https://ffmpeg.org/releases/ and run:

```powershell
./Installer/build-ffmpeg.ps1 -SourceArchive 'ffmpeg-9.0.3.tar.xz' -MsysRoot 'C:\msys64' -OutputDirectory '.artifacts/ffmpeg'
```

Copy the resulting `ffmpeg.exe` and `ffprobe.exe` to `App/tools` and `FFmpeg-build.txt` to `licenses/`.

The packaging script also requires the corresponding source archives in `licenses/sources`. These are local files, not part of Git:
- `ffmpeg-<version>.tar.xz` and its `.asc` signature;
- `taglib-sharp-2.3.0.0-source.tar.gz`: the `TaglibSharp-2.3.0.0` tag of https://github.com/mono/taglib-sharp, without `src/TaglibSharp.Tests` and `examples/covers`.

## Distribution and licenses

Faemyr is © 2026 Berkcan Kara. All rights reserved. The official releases are free to download and use; the source code is published for reading and review. See [LICENSE.md](LICENSE.md).

The repository contains source code, icon assets and third-party license notices, not your music library or personal application data. Large downloadable packages are distributed through GitHub Releases.

Third-party components keep their own licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and [licenses](licenses). Every package includes the license texts and the corresponding source code of the LGPL components (FFmpeg and TagLibSharp). The application and installer are not digitally signed yet.
