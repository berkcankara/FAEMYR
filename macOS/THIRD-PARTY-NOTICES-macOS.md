# Faemyr for macOS — Third-party notices

Faemyr itself is proprietary software; see `LICENSE.txt` next to this file. The macOS build is written in Swift and uses the
components and services below. Each remains the property of its copyright holders and is used under its own licence.

## Bundled components

The standard macOS package bundles no third-party code. Everything it uses for audio, tags, artwork and the library is
either Faemyr's own code or part of macOS.

### Optional FFmpeg helpers

A package built with audio helpers contains `Contents/Helpers/ffmpeg` and `Contents/Helpers/ffprobe` for Ogg, Opus, APE,
WavPack and DSD files. In that package:

- FFmpeg is licensed under the GNU Lesser General Public License, version 2.1 or later. The full licence text is
  `licenses/FFmpeg-LGPL-2.1.txt` and FFmpeg's own licence notes are `licenses/FFmpeg-LICENSE.md`.
- The exact version, configuration and build notes are in `licenses/FFmpeg-build.txt`.
- **Source offer:** the complete corresponding FFmpeg source code for the bundled helpers is available from the Faemyr
  release page on which the package was published (https://github.com/berkcankara/FAEMYR/releases) and from
  https://ffmpeg.org/releases/. On request through the repository's issue tracker it will be provided for at least
  three years after the package was released.
- FFmpeg runs as a separate process. You may replace the helpers with your own compatible builds.

If `Contents/Helpers` does not exist, the package contains no FFmpeg code and these files are not included.

## Parts of macOS used by Faemyr (not redistributed)

| Component | Licence |
| --- | --- |
| SQLite (the system `libsqlite3`) | Public domain — https://sqlite.org/copyright.html |
| Core Audio, AudioToolbox, AVFoundation, Accelerate, CryptoKit, Security, AppKit, SwiftUI | Part of macOS, under Apple's macOS licence |
| `zip`, `unzip`, `ditto` command-line tools (backups and diagnostics) | Part of macOS |

## Online services

Faemyr contacts these services only for the features named, and only with the information described in Settings:

| Service | Used for |
| --- | --- |
| LRCLIB (lrclib.net), lyrics.ovh | Lyrics, when online lyrics are turned on |
| Wikipedia / Wikimedia | Artist photos and biographies, when turned on |
| MusicBrainz and the Cover Art Archive | Cover search started by you (at most one MusicBrainz request per second) |
| ListenBrainz | Scrobbling, only after you connect an account |
| GitHub (api.github.com, github.com) | The daily update check and downloading an update you choose |

The content these services return remains under the terms of its providers.
