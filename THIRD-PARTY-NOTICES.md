# Faemyr — Third-party notices

Faemyr itself is proprietary software; see [LICENSE.md](LICENSE.md) (`LICENSE.txt` in the release packages). It includes or runs the components below. Each remains the property of its copyright holders and is distributed under its own licence. Licence texts are in the `licenses` folder. The corresponding source code for the LGPL components is in `licenses/sources`.

| Component | Version | Licence | Licence text | Source |
| --- | --- | --- | --- | --- |
| .NET and Windows Desktop runtime | 10.0.16, x64 | MIT, plus third-party notices | `dotnet-LICENSE.txt`, `dotnet-WindowsDesktop-LICENSE.txt`, `dotnet-THIRD-PARTY-NOTICES.txt` | https://github.com/dotnet/runtime , https://github.com/dotnet/wpf |
| NAudio | 2.2.1 | MIT | `NAudio-LICENSE.txt` | https://github.com/naudio/NAudio/tree/v2.2.1 |
| TagLibSharp | 2.3.0 | LGPL-2.1 | `TagLibSharp-LGPL-2.1.txt` | `sources/taglib-sharp-2.3.0.0-source.tar.gz`; https://github.com/mono/taglib-sharp/tree/TaglibSharp-2.3.0.0 |
| Microsoft.Data.Sqlite | 10.0.16 | MIT | `Microsoft.Data.Sqlite-LICENSE.txt` | https://github.com/dotnet/dotnet/tree/70751fcf866e05a69b085a8d9e233b5da81aef80/src/efcore |
| SQLitePCLRaw | 2.1.14 | Apache-2.0 | `SQLitePCLRaw-LICENSE.txt`, `SQLitePCLRaw-NOTICE.txt` | https://github.com/ericsink/SQLitePCL.raw/tree/v2.1.14 |
| SQLite (`e_sqlite3.dll`) | from SQLitePCLRaw 2.1.14 | Public domain | `SQLitePCLRaw-NOTICE.txt` | https://sqlite.org |
| WavPack command-line tools | 5.9.0, official Win64 | BSD-3-Clause | `WavPack-LICENSE.txt` | https://github.com/dbry/WavPack/releases/tag/5.9.0 |
| FFmpeg (`ffmpeg.exe`, `ffprobe.exe`) | 9.0.3, built for Faemyr | LGPL-2.1-or-later | `FFmpeg-LICENSE.md`, `FFmpeg-LGPL-2.1.txt` | `sources/ffmpeg-9.0.3.tar.xz`; https://ffmpeg.org/releases/ |
| zlib, linked into FFmpeg | MSYS2 UCRT64 package | zlib | `zlib-LICENSE.txt` | https://zlib.net |
| MinGW-w64 runtime, linked into FFmpeg | MSYS2 UCRT64 package | MinGW-w64 runtime licence (permissive, partly public domain) | `MinGW-w64-runtime-LICENSE.txt` | https://www.mingw-w64.org |
| winpthreads (MinGW-w64), linked into FFmpeg | MSYS2 UCRT64 package | MIT and BSD-style | `winpthreads-LICENSE.txt` | https://www.mingw-w64.org |

## FFmpeg

Faemyr ships its own audio-only FFmpeg build. It was compiled from the unmodified official FFmpeg 9.0.3 release, whose signature was verified with the FFmpeg release signing key. The build uses FFmpeg's native decoders and links only zlib and the MinGW-w64 runtime libraries. It does not use `--enable-gpl`, `--enable-version3`, `--enable-nonfree` or any external codec library.

- The exact configuration and the version output are in `licenses/FFmpeg-build.txt`.
- The build scripts are in `licenses/sources/ffmpeg-build`.
- The unmodified source archive is `licenses/sources/ffmpeg-9.0.3.tar.xz`.

FFmpeg runs as a separate helper process. You may replace `tools/ffmpeg.exe` and `tools/ffprobe.exe` with your own compatible builds.

## TagLibSharp

TagLibSharp is used unmodified as the separate, replaceable assembly `TagLibSharp.dll`. Its source code, without the upstream test-media files, is in `licenses/sources/taglib-sharp-2.3.0.0-source.tar.gz`. You may replace the DLL with a modified, compatible build. Faemyr's licence permits the reverse engineering necessary to debug such modifications.

Upstream package records for the NuGet components are in `licenses/nuget`.

## Online services and content

Faemyr does not bundle the services or content below. It contacts them only for the features described.

### LRCLIB (optional online lyrics)

Faemyr can query the public LRCLIB API on explicit user request for plain or line-synchronized lyrics. Documentation: https://lrclib.net/docs . Retrieved lyrics remain attributed to LRCLIB in the player and are stored only in the user's local data directory.

### lyrics.ovh (optional alternate lyrics)

When LRCLIB fails or has no matching record, an explicit user lookup can query the lyrics.ovh public API by artist and title. Service source: https://github.com/NTag/lyrics.ovh . Results are plain text and are cached in local user data.

### Wikipedia biographies

Artist biographies are summaries from Wikipedia under CC BY-SA 4.0 (https://creativecommons.org/licenses/by-sa/4.0/). The artist profile links to the source article and the licence.

### Artist photographs

Artist photographs are obtained on demand from Wikipedia / Wikimedia Commons. Individual images retain their own licence. The application stores the source page, author and licence with each cached image and shows attribution and a source link in the artist profile.

### Update check

When enabled, Faemyr asks the GitHub Releases API (https://api.github.com) for the latest Faemyr release. No personal data is sent.
