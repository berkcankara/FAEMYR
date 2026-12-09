# Faemyr 1.0.0 for macOS

The first release of Faemyr for macOS that is no longer a preview, alongside Faemyr 1.0.0 for Windows. It runs on **Apple silicon only** (M1 or newer) with macOS 14 Sonoma or newer. The app is **not notarized by Apple**, so macOS asks for confirmation the first time it is opened (see Downloads). Your library and settings from the 0.10.54 preview are kept.

From 1.0.0 the update check offers only final macOS releases; preview builds are no longer offered.

## New

- **Album and playlist pages with the Windows design.**
  - Pages share one header, with a Play button that shuffles the page's tracks into the queue.
  - The format box is a glass pill with a metal rim by resolution: bronze up to 16-bit/48 kHz, silver above that, gold from 24-bit/192 kHz and for DSD.
  - The page buttons are smaller and round, and the check boxes are new.
  - The header and track list scroll as one framed page. Reopening an album returns to where you were; another album starts at the top.
- **Sleep timer** (the moon beside the volume): stop after 15–90 minutes or at the end of the track, album or queue. The last eight seconds fade out without touching the saved volume.
- **Headphone crossfeed** (Settings → Equalizer): Light, Chu Moy and Jan Meier. No frequency is boosted, and full-scale stereo cannot clip.
- **Album crossfade** (Settings → Audio, off by default): 2–12 seconds, only when playback moves on by itself to a track from another album.
  - The equal-gain curve never clips.
  - Within an album playback stays gapless and bit-perfect, and the signal path says when the overlap is not bit-perfect.
- **Listening statistics page**: most played tracks, albums and artists for all time, the last 30 days or a calendar year. Every listen is recorded with its date in `listening-log.jsonl` on this Mac.
- **Local radio**: continuous playback of similar tracks from your own library, started from the queue page, a track or an album.
- **Browse page**: genres, years, composers and folders.
- **M3U/M3U8**: import and export of playlists.
- **Tag editor**: title, artist, album artist, album, genre, year, composer, track and disc number, and the cover.
  - By default every change stays inside Faemyr (`tag-overrides.json`) and no music file is modified. These changes follow files that are moved or renamed.
  - Writing to the files themselves is opt-in and **FLAC only** on macOS. The audio is compared byte for byte before a file is replaced, and every change can be undone from the tag history.
- **Cover search**, only when you ask: the album and artist names go to MusicBrainz, and images come from the Cover Art Archive.
- **ListenBrainz scrobbling** (Settings → Accounts).
  - Nothing is sent until you connect an account, and the token is kept in the macOS Keychain.
  - **Last.fm is not available in this build.**
- **Maintenance** (Settings → Maintenance):
  - an update check against GitHub releases, verified with `SHA256SUMS.txt`;
  - a daily backup of your settings and library data, with restore at the next start;
  - an error log and a diagnostics package with no personal data;
  - the licence and third-party notices.
- **Fullscreen visualizer**: scenes driven by the music, with the classic or the glass style, and lyrics beside it if you like.
- **Redesigned settings**: nine categories, one card per setting, and a search box (⌘F).
- **Keyboard and VoiceOver**:
  - Space plays or pauses (unless you are typing), and ⌘← / ⌘→ change track.
  - Tab, ⇧Tab and ⌃F6 move between the sidebar, page, right panel and player, with a visible focus ring.
  - Every icon-only button has a VoiceOver name in Turkish and English.
- **Accessibility settings are followed**: Increase Contrast, Reduce Motion (no automatic scene changes, fades instead of movement) and Reduce Transparency.

## Improved

- A whole album folder moved into a music folder, or moved between folders inside one, appears in the library within a few seconds without a rescan. App-only tag changes follow the moved files.
- Leaving fullscreen puts the window back as it was: at its own size, or zoomed if it was zoomed. A window that was already in full screen stays there when the fullscreen player closes.
- Restoring a backup checks the archive before anything is extracted, then checks again what was extracted. A backup made on Windows restores only its settings that do not depend on file paths; your Mac library is never replaced by it.
- At the smallest window size (1120×720) every sidebar page stays visible, and a playlist page keeps its title and Play button: the buttons move below the title, and Play becomes a round button if needed.
- A music folder that is not available, for example on a disconnected disk, is marked in Settings → Music library.
- The smart playlist window is tall enough to show Filter examples, and a rule you wrote yourself no longer shows a preset name.
- The preview notice is gone from the sidebar, the About window and Settings.

## Fixed

- Music folder permissions are kept across launches and updates.
- Fullscreen artwork stays centered when the player hides.
- Pressing Esc or the green button in the fullscreen player now closes the player as well. Before, the player stayed open in a normal window.
- A folder change that happened during a library scan was dropped; now it is scanned right after.
- Tracks in a music folder reached through a symbolic link are now removed when their files are deleted or the folder is removed from the library.
- With Increase Contrast on, every second row of a track list turned solid black (light theme) or solid white (dark themes) and hid its text.
- English: counts of one read "1 album", "1 track", "1 folder" and "1 channel", the Duration column header fits, and the last Turkish labels in Settings are translated.
- Browse: inside a genre, year or composer, the line under the title counts that selection, not the whole library.

## Not tested on real hardware

These were tested only in automated checks on this Mac: offscreen windows, made-up audio files, and offline rendering with no audio device. They have not yet been checked by hand:

- **Audio output on a real device**: the bit-perfect signal path, exclusive/Hog Mode and sample-rate switching. Also how the crossfade, crossfeed and sleep fade sound on speakers and headphones.
- **On screen**: the visualizer on a ProMotion display (120 Hz), its pause when hidden and its 60 fps cap on battery. Also the lyrics blur and the fade timings.
- **VoiceOver speech, keyboard focus rings, and the accessibility settings switched live.**
- **Network and accounts**: a real update download, restore and restart through the app, a real cover search and a real ListenBrainz account.
- **Tag writing on your own FLAC files** (tested on made-up FLAC files only).

Not in the macOS version yet: DoP and native DSD output, ASIO (Windows only), Last.fm, tag writing for MP3, M4A and WavPack, and appearance profiles.

## Downloads

- `Faemyr-macOS-arm64-1.0.0.zip`: the app, for Apple silicon Macs.
- `SHA256SUMS.txt`: checksums. Check the download with `shasum -a 256 -c SHA256SUMS.txt` in the download folder.

To install, unzip, move **Faemyr.app** to Applications, then right-click it and choose **Open**. Confirm once; this is needed because the app is not notarized. Your data stays in `~/Library/Application Support/Faemyr`. Back it up before updating if you want to be safe.

The Windows 1.0.0 release stays marked as the latest release on the Releases page, so Windows copies are not offered this Mac-only download.
