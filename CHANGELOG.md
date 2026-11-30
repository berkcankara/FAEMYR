# Changelog

## 0.10.54

- When a track with no lyrics in the file or the offline cache starts playing, Faemyr now searches LRCLIB (and lyrics.ovh as a fallback) once on its own, after a 1.5-second delay so skipping through tracks sends nothing. Found lyrics are shown at once and cached. Once a service has answered, found or not, that track is not searched automatically again; a network error leaves it eligible for a later play. Only title, artist, album and duration are sent, as with the manual search. The search can be turned off in Settings → Lyrics. Covered by `--fullscreen-lyrics-test` and the experience tests; a live check (`--lyrics-auto-live-check`) found 36 timed lines for a reference recording with one request.
- `Installer/build-installer.ps1` now also runs in Windows PowerShell 5.1: it no longer needs `Path.GetRelativePath`, loads the ZIP types explicitly and is saved with a UTF-8 BOM so the Turkish text in `readme.txt` is read correctly.
- Restored `Icon/Faemyr.png`, the source image for `build-icon.ps1`. The previous file was truncated and showed only the top of the icon. The application, setup and shortcut icons were not affected.
- Fixed a large white area in the album, artist and playlist galleries for about a second at startup. While the library loads the window is disabled, and the galleries used the default Windows list template, which paints its background white when disabled. The galleries now use their own template, which keeps the theme background, and the startup test checks that no large white surface appears while loading.
- Removed the white window flash at startup. The main window stays hidden (DWM cloak) until its first themed frame has been drawn, then appears at once, with a 3-second fallback so it can never stay hidden. Areas exposed before WPF redraws, such as during resizing, now clear to the theme background instead of white. Startup time is unchanged (first frame about 1.05 s in three runs before and after, with an empty test library). Covered by `--startup-smoke-test`.
- Alternating track-list rows are now clearly visible in album pages, All tracks and other track lists. The OLED theme previously drew them fully transparent, and the dark, warm and light themes used a barely visible 3.5% tint; all themes now use a subtle 7% tint that stays lighter than hover and selection. The existing "Use alternating row color" setting still turns them off.
- The All tracks page no longer shows the track number column; album, playlist, queue and favorites lists keep it. Star ratings in track lists are now vertically centered in the row instead of sitting on the artist line.
- Tracks whose file contains untimed lyrics now show a "Find synced lyrics" button in the right panel. Timed lyrics found online replace the untimed ones and are reused next time from the offline cache; the music file is never changed. If only untimed lyrics are found online, the file's own lyrics stay. Timed lyrics in the file still take precedence. Covered by the lyrics tests and `--fullscreen-lyrics-test`.
- Fixed the average bitrate description in the right panel and the Bitrate column tooltip appearing in Turkish when the interface language is English. Covered by `--localization-test`.
- The settings window no longer locks the player. While it is open you can browse the library, go back, search and try fullscreen with the previewed settings applied. Save keeps the changes and Cancel (or closing the window) reverts them, as before. The sidebar now highlights the page you are on. Added a UI test (`--settings-window-test`).
- The fullscreen player background now visibly reacts to the music. Three soft lights colored from the album artwork sit behind the cover. Bass enlarges and brightens the main light and pulses on beats; mids and treble drive the other two. The lights drift slowly, faster as the music gets busier, and settle into a still glow when playback pauses. Analysis is read-only and does not change the audio. Motion stays off when Windows animations are disabled.
- Track changes in fullscreen are now smooth: the previous cover fades out over the new one, the background gradient and light colors crossfade to the new album, and the title and lyrics fade in. Added an offline test (`--fullscreen-motion-test`).
- Added a parametric equalizer (Settings → Equalizer) with up to 10 peak, shelf and pass bands, a live response curve, presets, and AutoEQ / Equalizer APO `ParametricEQ.txt` import. It is off by default. When it is off or flat, audio is not processed and bit-perfect paths are unchanged. When it is on, it runs in double precision as the last stage before the device, after read-ahead and in the device's own format. It lowers the preamp automatically to prevent clipping (no limiter), uses 24/32-bit Exclusive output, and is shown in the signal path as not bit-perfect. Band edits are heard within about 0.2 seconds without reopening the device; turning it on or off restarts playback in place. It is never applied to DSD/DoP. Added offline (`--equalizer-test`) and zero-PCM device (`--equalizer-device-test`) tests.
- Top-bar search results now open in an enlarged panel below the search box, grouped into artists, albums, playlists and tracks. The open page is no longer filtered. Choosing an artist, album or playlist opens it; choosing a track plays it with the matching tracks as the queue. Advanced filters such as `artist:` and `rating:>=4` work in the panel. Use Down to enter the results, Enter to open the first result and Esc to close the panel.
- Fixed search ignoring matches that differ only in the letter I when Windows uses Turkish. For example, `egoist` now finds EGOIST, and `istanbul` finds İSTANBUL. I, ı, İ and i match each other in library, artist, playlist and panel-field searches, including `artist:` and `album:` filters. Other letters, including accented letters, still need to match exactly apart from case. Added an offline search test (`--search-text-test`).
- The WASAPI output thread now reads and decodes audio outside its device lock. Pause, playback position and visualizer clock reads no longer wait on slow file reads, resampling or DoP preparation. Stop halts the endpoint immediately even while a read is in progress.
- Frames read while pausing are queued, not dropped, so resumed playback stays sample-exact. Audio stopped during a read is discarded without reaching the endpoint.
- Stopping, seeking or changing tracks during streaming playback no longer waits for a stalled decoder, such as one reading from an unresponsive network drive. Previously the interface could freeze for up to 10 seconds. The audio device is still released immediately, and the decoder is aborted at once. The rest of the decoder chain is now disposed in the background, and only after its last read has finished. Previously a stalled read could be disposed while it was still in progress.
- Added an offline decoder shutdown test (`--decoder-release-test`).
- The library no longer loads each track's raw FFprobe output into memory at startup. This data made up about 61% of a measured 3,776-track library database. The raw technical data view and the bitrate fallback now read it on demand. On that library, private memory dropped from about 178 MB to 141 MB and the time until the library is interactive dropped by about 150 ms.
- The library database format is unchanged. A save keeps the stored FFprobe data even when it was not loaded, and relinking a moved file preserves it. Added an offline data-preservation test (`--library-probe-test`).
- Added an offline render-loop test (`--wasapi-render-test`) that uses a synthetic endpoint and never opens a real audio device.
- Fixed the fullscreen player test measuring its layout baseline before Windows had finished maximizing the window. The test now waits for the window to settle, and all 85 of its checks run.
- Aligned the desktop playback test with Windows media session (SMTC) key routing. When SMTC is active, the test now verifies that no global hotkeys are registered and exercises transport controls through the session path.

## 0.10.53

- Reduced library startup work and moved saved queue availability checks off the UI thread.
- Reused artist credit parsing and numeric search conditions within collection queries.
- Reduced repeated gallery refreshes during folder checks and limited edition analysis to affected albums during import.
- Reused gallery row positions while scrolling and shared repeated metadata tags in memory.
- Skipped album-wide ReplayGain lookups during playback setup in track and off modes.
- Released completed waveform work for removed tracks and recovered from null waveform bands in older or damaged cache files.
- Skipped redundant updates to the title bar, volume controls and mini player mode indicators.

## 0.10.52

- Stabilized pixel-based scrolling in album and artist galleries, including letter-grouped rows and reversing direction at the bottom.
- Kept a larger, memory-bounded artwork cache and reduced redundant artist portrait loads and edge-fade work.
- Added active-mode dots beneath shuffle and repeat in the main, fullscreen and mini players.

## 0.10.51

- Fixed stale Windows Start menu and desktop shortcut icons by introducing a dedicated versioned icon file and updating shortcut generation.

## 0.10.50

- Introduced the new Faemyr app icon: a flowing F monogram with an integrated star. Updated Windows executable, window, taskbar, shortcut and installer artwork.

## 0.10.49

- Completed the Faemyr rebrand across the project, icon, installer and repository names.
- Updated GitHub repository links and English documentation.
- Preserved library data and compatibility with existing installations and shortcuts.

## 0.10.48

- Renamed Lyra to Faemyr. The Windows application identity, interface, installer and portable package now use the new name.
- Existing libraries, settings, favorites and music files are preserved. Legacy shortcuts can open the renamed application.

## 0.10.47

- Multi-disc albums are separated into numbered disc sections. Disc metadata takes priority; CD/Disc/Disk folder names provide a fallback. Single-disc albums retain their original layout.

## 0.10.46

- Refined the grouped-view icon and matched its inactive border to the sort menu. Increased contrast in collection and settings navigation buttons.

## 0.10.45

- Added a grouped-view toggle next to the album and artist sorting menus. The shared preference persists between sessions.

## 0.10.44

- Alphabetical album and artist collections can be grouped by initial letter, with a # section for numbers and symbols. Non-alphabetical album sorts retain the flat grid.

## 0.10.43

- Added a module transparency option that lets the blurred album backdrop show through high-opacity panels without reducing text or artwork contrast.

## 0.10.42

- Album and artist collection pages use the currently playing album's dynamic artwork backdrop. Album details prioritize the selected album; other pages fade back to the theme color.

## 0.10.41

- Clicking the current track title in the right panel opens its album without changing playback or the queue.

## 0.10.40

- Fixed incorrectly split artist names containing ampersands, including Above & Beyond. Full group names are retained, guest artists do not create duplicate profiles, and existing navigation is restored to the correct profile. Music tags remain unchanged.

## 0.10.39

- Redesigned the interface with modular panels and soft fade effects at content edges.
- Optimized the Albums and Artists pages.
- Added click-to-seek to synchronized lyrics.
- Redesigned artist profiles with better imagery and localized biographies.
- Repositioned fullscreen and mini-player controls symmetrically.
- Added smooth artwork movement when fullscreen lyrics are toggled.
- Added editable cover artwork for smart playlists.
- Introduced the live spectrogram visualizer.
- Restored native Windows minimize, restore and maximize animations.
- Added a hideable right-hand now-playing panel.
- Redesigned the top bar with back navigation, search, the panel toggle and now-playing information when the panel is hidden.
- Improved OLED theme button accessibility.
- Fixed blank fullscreen lyrics when the next track has no cached lyrics.
- Added a Windows x64 setup wizard with a selectable install location and Start menu/desktop shortcuts. A portable ZIP is also available.
