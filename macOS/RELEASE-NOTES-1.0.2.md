# Faemyr 1.0.2 for macOS

An update to Faemyr 1.0.1 for macOS, released with the same version number as Faemyr 1.0.2 for Windows. It runs on **Apple silicon only** (M1 or newer) with macOS 14 Sonoma or newer. The app is **not notarized by Apple**, so macOS asks for confirmation the first time it is opened (see Downloads). Your library and settings from 1.0.1 are kept.

## New

- **One-click updates**:
  - Clicking the "Update available" badge, or **Update to Faemyr X** in Settings → Maintenance, asks once.
  - If you agree, Faemyr downloads the new version, checks it against the release's `SHA256SUMS.txt`, replaces Faemyr.app and opens it again.
  - The badge shows the progress: "Downloading · N %", "Preparing…" and "Installing…".
- **What is checked before an update is installed**:
  - Only Faemyr.app may come out of the download.
  - Its version must be the release's version.
  - Its signature must be intact and come from the same signer as the installed app.
  - If anything fails, the previous version stays exactly as it was.
  - Your library, favorites, playlists and settings are kept outside the app, in `~/Library/Application Support/Faemyr`, and an update does not touch them.
- **When Faemyr cannot replace itself**: an app opened straight from Downloads, from a disk image, or from a folder your account cannot write to (for example a copy in Applications owned by another account) cannot be replaced without an administrator password. In that case the click opens the download page instead, as before. Faemyr never asks for an administrator password.

## Updating to 1.0.2

One-click updates work from 1.0.2 on. To get 1.0.2 itself, install it by hand once, as before (see Downloads). Later versions can then be installed from inside Faemyr.

## Not tested on real hardware

These changes were checked only in automated checks on this Mac:
- scratch folders, a simulated GitHub and made-up apps;
- the real update helper, run against copies of the app;
- damaged, mismatched and unsafe downloads, and failures part-way through the replacement (the previous app comes back each time).

A real one-click update of an installed Faemyr has not happened yet. The first one will be the update after 1.0.2, so the confirmation dialog, the relaunch and a live download from GitHub are still untested by hand. Audio output on a real device and VoiceOver speech also remain untested by hand, as listed in the 1.0.0 notes.

## Downloads

- `Faemyr-macOS-arm64-1.0.2.zip`: the app, for Apple silicon Macs.
- `SHA256SUMS.txt`: checksums. Check the download with `shasum -a 256 -c SHA256SUMS.txt` in the download folder.

To install, unzip, move **Faemyr.app** to Applications (replacing 1.0.1), then right-click it and choose **Open**. Confirm once; this is needed because the app is not notarized. Your data stays in `~/Library/Application Support/Faemyr`.

The Windows 1.0.2 release stays marked as the latest release on the Releases page, so Windows copies are not offered this Mac-only download.
