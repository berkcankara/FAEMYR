# Faemyr 1.0.1 for macOS

A small update to Faemyr 1.0.0 for macOS. It runs on **Apple silicon only** (M1 or newer) with macOS 14 Sonoma or newer. The app is **not notarized by Apple**, so macOS asks for confirmation the first time it is opened (see Downloads). Your library and settings from 1.0.0 are kept.

## Changed

- **Update badge**: the badge at the top right now reads "Update available" with a download icon instead of the version number, and stands out more. The version is in its tooltip and its VoiceOver name. It still appears only when a newer final macOS release exists, and a click opens Settings → Maintenance.
- **Play on All tracks**: the All tracks page now has the shuffle Play button in its header, like Albums, Artists, Browse and Favorites. It plays the tracks the page shows, after the smart view, the star filter and the search, in a random order; your shuffle setting is not changed.
- **Lyrics in the right panel**:
  - The list fades out at the top and bottom, as on Windows, wherever more lines lie beyond the edge. The first and last lines stay fully visible at the start and end of the song.
  - The "Synced lyrics" line under the title is gone, since "• Synced" beside the title already says it. Plain and instrumental lyrics keep their label.

## Fixed

- At the smallest window size (1120×720), the "Filter help" button on All tracks was cut off. The filter boxes now get narrower first, and if there is still no room the button becomes a round "?".

## Not tested on real hardware

As with 1.0.0, these changes were checked only in automated checks on this Mac (offscreen windows and made-up tracks). The lyrics fade while scrolling and the update badge's hover and tooltip have not yet been checked by hand on screen. Audio output on a real device, VoiceOver speech and a real update download remain untested by hand, as listed in the 1.0.0 notes.

## Downloads

- `Faemyr-macOS-arm64-1.0.1.zip`: the app, for Apple silicon Macs.
- `SHA256SUMS.txt`: checksums. Check the download with `shasum -a 256 -c SHA256SUMS.txt` in the download folder.

To install, unzip, move **Faemyr.app** to Applications (replacing 1.0.0), then right-click it and choose **Open**. Confirm once; this is needed because the app is not notarized. Your data stays in `~/Library/Application Support/Faemyr`.

The Windows 1.0.0 release stays marked as the latest release on the Releases page, so Windows copies are not offered this Mac-only download.
