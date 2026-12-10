import Foundation
import Darwin

// Port of AppUpdater.cs (Windows 1.0.2, portable path), adapted to a macOS app bundle.
//
// The release's macOS ZIP is downloaded and checked against the release's SHA256SUMS.txt (UpdateChecker.download),
// then unpacked into a private temporary folder and checked again: only a Faemyr.app may come out of it, without links
// or special files, with Faemyr's bundle identifier, the release's version and an intact code signature (the signature
// the release ZIP carries, never re-signed here). The new Faemyr from that folder (started with --apply-update) waits
// for this one to quit, copies itself beside the installed app, renames the installed app to .Faemyr-previous.app,
// renames the new one into place and opens it. If any step fails the old app is put back exactly as it was.
// The previous app and the temporary folder are removed on the next successful start.
//
// User data lives outside the bundle (~/Library/Application Support/Faemyr), so the swap never touches it.
// An app that runs translocated (opened from Downloads), from a read-only disk image or from a folder this account
// cannot write to (for example an /Applications copy owned by root) is not replaced: the download page opens instead,
// and Faemyr never asks for an administrator password.
public enum AppUpdater {
    public enum Method: Equatable, Sendable { case install, page }
    public static let applyArgument = "--apply-update"
    public static let previousName = ".Faemyr-previous.app"
    static let stagingPrefix = ".Faemyr-update-"
    public static let bundleIdentifier = "com.faemyr.music-player"
    nonisolated(unsafe) public static var downloadFolderOverride: String?
    /// Private per-user temporary folder for the download and the unpacked app.
    public static var downloadFolder: String { downloadFolderOverride ?? (NSTemporaryDirectory() as NSString).appendingPathComponent("Faemyr-update") }

    static func failure(_ text: String) -> Error { MetadataError.message(text) }

    // MARK: How this copy can take the update

    /// .install when the release has a checked ZIP and this bundle can be replaced without extra rights.
    public static func method(_ update: UpdateInfo?, bundle: String) -> Method {
        if let update, !installable(update) { return .page }
        return canReplace(bundle) ? .install : .page
    }
    /// The release has a ZIP of the app (a disk image is not unpacked here) and a checksum file.
    public static func installable(_ update: UpdateInfo) -> Bool {
        update.sumsURL != nil && update.assetURL != nil && (update.assetName ?? "").lowercased().hasSuffix(".zip")
    }

    public static func canReplace(_ bundle: String) -> Bool {
        let b = (bundle as NSString).standardizingPath
        guard b.hasSuffix(".app"), !b.contains("/AppTranslocation/"), isFaemyr(b, version: nil) else { return false }
        let parent = (b as NSString).deletingLastPathComponent
        // The rename needs the folder; removing the previous copy later needs the bundle itself.
        guard access(parent, W_OK) == 0, access(b, W_OK) == 0, access(b + "/Contents", W_OK) == 0 else { return false }
        // access() does not see read-only volumes (a mounted disk image) or every ACL: try for real.
        let probe = (parent as NSString).appendingPathComponent(".faemyr-write-test-" + UUID().uuidString)
        guard FileManager.default.createFile(atPath: probe, contents: Data()) else { return false }
        try? FileManager.default.removeItem(atPath: probe)
        return true
    }

    /// A Faemyr bundle (by identifier and executable), optionally of exactly `version`.
    public static func isFaemyr(_ app: String, version: String?) -> Bool {
        guard let info = NSDictionary(contentsOfFile: app + "/Contents/Info.plist") as? [String: Any],
              info["CFBundleIdentifier"] as? String == bundleIdentifier, info["CFBundleExecutable"] as? String == "Faemyr",
              FileManager.default.isExecutableFile(atPath: app + "/Contents/MacOS/Faemyr") else { return false }
        guard let version else { return true }
        let shipped = info["CFBundleShortVersionString"] as? String
        return UpdateChecker.parse(shipped) != nil && UpdateChecker.parse(shipped) == UpdateChecker.parse(version)
    }
    public static func version(of app: String) -> String? {
        (NSDictionary(contentsOfFile: app + "/Contents/Info.plist") as? [String: Any])?["CFBundleShortVersionString"] as? String
    }

    // MARK: Unpack and check

    /// Unpacks the checked ZIP into a fresh private folder and returns the new Faemyr.app in it. `requirement` is the
    /// running app's designated requirement when it is signed with a certificate: the new app must meet it.
    public static func unpack(_ zip: String, version: String, requirement: String?, into folder: String? = nil) throws -> String {
        func bad(_ why: String) -> Error { failure(tr("Güncelleme paketi geçerli değil.") + " (" + why + ")") }
        // 1. The archive's own directory, before anything is written: only Faemyr.app/…, no "..", no links.
        let entries = try DataBackup.zipEntries(zip, maxEntries: 20_000, invalid: "Güncelleme paketi geçerli değil.")
        guard !entries.isEmpty else { throw bad("empty") }
        for e in entries {
            let n = e.name, parts = n.split(separator: "/", omittingEmptySubsequences: false)
            guard !n.hasPrefix("/"), !n.contains("\\"), !n.contains("\0"), parts.first == "Faemyr.app",
                  !parts.contains(where: { $0 == ".." || $0 == "." }) else { throw bad("path outside Faemyr.app: " + n) }
            let kind = e.mode & 0o170000
            if e.unix, kind != 0, kind != 0o100000, kind != 0o040000 { throw bad("link or special file: " + n) }
        }
        // 2. Extract into a new private folder, without extended attributes or quarantine.
        let root = folder ?? (downloadFolder as NSString).appendingPathComponent("app-" + version)
        try? FileManager.default.removeItem(atPath: root)
        try FileManager.default.createDirectory(atPath: root, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        do { _ = try DataBackup.tool("/usr/bin/ditto", ["-x", "-k", "--norsrc", "--noextattr", "--noacl", "--noqtn", zip, root]) }
        catch { throw bad("could not be unpacked") }
        // 3. What actually landed.
        let top = (try FileManager.default.contentsOfDirectory(atPath: root)).filter { $0 != ".DS_Store" }
        guard top == ["Faemyr.app"] else { throw bad("unexpected items: " + top.joined(separator: ", ")) }
        let app = (root as NSString).appendingPathComponent("Faemyr.app")
        if let walk = FileManager.default.enumerator(atPath: app) {
            while let rel = walk.nextObject() as? String {
                let type = (try FileManager.default.attributesOfItem(atPath: app + "/" + rel))[.type] as? FileAttributeType
                guard type == .typeRegular || type == .typeDirectory else { throw bad("link or special file: " + rel) }
            }
        }
        guard isFaemyr(app, version: nil) else { throw bad("Faemyr.app is missing or incomplete") }
        guard isFaemyr(app, version: version) else { throw bad("holds Faemyr \(Self.version(of: app) ?? "?"), not \(version)") }
        // 4. A quarantine flag would make macOS stop the relaunch; the download never sets one and ditto drops it,
        //    so finding one means something else touched the folder.
        guard !hasQuarantine(app) else { throw bad("quarantined") }
        // 5. The signature the release carries must be intact (and, for a certificate-signed Faemyr, the same signer).
        try verifySignature(app, requirement: requirement)
        return app
    }

    public static func hasQuarantine(_ path: String) -> Bool {
        var paths = [path]
        if let walk = FileManager.default.enumerator(atPath: path) { while let rel = walk.nextObject() as? String { paths.append(path + "/" + rel) } }
        return paths.contains { getxattr($0, "com.apple.quarantine", nil, 0, 0, XATTR_NOFOLLOW) >= 0 }
    }

    static func run(_ tool: String, _ args: [String]) -> (status: Int32, out: String, err: String) {
        let p = Process(); p.executableURL = URL(fileURLWithPath: tool); p.arguments = args
        let out = Pipe(), err = Pipe(); p.standardOutput = out; p.standardError = err
        do { try p.run() } catch { return (-1, "", error.localizedDescription) }
        let o = out.fileHandleForReading.readDataToEndOfFile(), e = err.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        return (p.terminationStatus, String(decoding: o, as: UTF8.self), String(decoding: e, as: UTF8.self))
    }

    public static func verifySignature(_ app: String, requirement: String?) throws {
        var args = ["--verify", "--deep", "--strict"]
        if let requirement { args += ["-R", "=" + requirement] }
        let r = run("/usr/bin/codesign", args + [app])
        guard r.status == 0 else {
            let last = r.err.trimmingCharacters(in: .whitespacesAndNewlines).split(separator: "\n").last.map(String.init) ?? "invalid"
            throw failure(tr("Güncelleme paketi geçerli değil.") + " (signature: " + last.replacingOccurrences(of: app, with: "Faemyr.app") + ")")
        }
    }

    /// The designated requirement of a certificate-signed app; nil for ad-hoc signatures (they name one exact build).
    public static func designatedRequirement(_ app: String) -> String? {
        let r = run("/usr/bin/codesign", ["-d", "-r-", app])
        guard r.status == 0, let line = (r.out + "\n" + r.err).split(separator: "\n").first(where: { $0.hasPrefix("designated => ") }) else { return nil }
        let req = String(line.dropFirst("designated => ".count))
        return req.contains("cdhash") ? nil : req
    }

    // MARK: Swap

    /// Tests make one step fail to prove the rollback: "copy", "swap" or "check".
    nonisolated(unsafe) public static var failStep: ((String) -> Bool)?

    /// Replaces the Faemyr.app at `target` with `source`. Returns only when the new version is in place; on failure the
    /// old app is back at `target` before the error is thrown. The old app stays beside it as .Faemyr-previous.app.
    public static func apply(source: String, target: String, version: String) throws {
        let fm = FileManager.default
        let src = (source as NSString).standardizingPath, dst = (target as NSString).standardizingPath
        guard src != dst, !src.hasPrefix(dst + "/") else { throw failure("The new version cannot replace itself.") }
        guard isFaemyr(src, version: version) else { throw failure("The new version is incomplete.") }
        guard dst.hasSuffix(".app"), isFaemyr(dst, version: nil) else { throw failure("The app to update is not Faemyr.") }
        let parent = (dst as NSString).deletingLastPathComponent
        let staging = (parent as NSString).appendingPathComponent(stagingPrefix + UUID().uuidString.prefix(8) + ".app")
        let previous = (parent as NSString).appendingPathComponent(previousName)
        // 1. Copy the new app beside the old one, so the swap is two renames on one volume.
        do {
            if failStep?("copy") == true { throw failure("Simulated copy failure") }
            try fm.copyItem(atPath: src, toPath: staging)
            guard isFaemyr(staging, version: version) else { throw failure("The copied app is incomplete.") }
        } catch { try? fm.removeItem(atPath: staging); throw error }
        // 2. An older leftover is removed first; if it cannot be, nothing is touched.
        if fm.fileExists(atPath: previous) { try? fm.removeItem(atPath: previous) }
        guard !fm.fileExists(atPath: previous) else { try? fm.removeItem(atPath: staging); throw failure("\(previousName) could not be removed.") }
        // 3. Old aside, new in place; back as it was on any failure.
        do { try fm.moveItem(atPath: dst, toPath: previous) } catch { try? fm.removeItem(atPath: staging); throw error }
        do {
            if failStep?("swap") == true { throw failure("Simulated swap failure") }
            try fm.moveItem(atPath: staging, toPath: dst)
            if failStep?("check") == true { throw failure("Simulated check failure") }
            guard isFaemyr(dst, version: version) else { throw failure("The new app is incomplete after the swap.") }
        } catch {
            if fm.fileExists(atPath: dst) { try? fm.removeItem(atPath: dst) }
            do { try fm.moveItem(atPath: previous, toPath: dst) }
            catch { ErrorLog.write("Update rollback", error, context: "The previous Faemyr is at \(previous)") }
            try? fm.removeItem(atPath: staging)
            throw error
        }
    }

    // MARK: Helper

    /// The command the unpacked Faemyr runs to replace `target` after process `pid` has quit.
    public static func helperCommand(app: String, target: String, pid: Int32, version: String) -> (executable: String, arguments: [String]) {
        (app + "/Contents/MacOS/Faemyr", [applyArgument, target, String(pid), version])
    }

    public static func waitForExit(_ pid: Int32, timeout: TimeInterval = 60) -> Bool {
        let end = Date().addingTimeInterval(timeout)
        while kill(pid, 0) == 0 || errno == EPERM {
            if Date() > end { return false }
            usleep(100_000)
        }
        return true
    }

    /// Runs in the unpacked Faemyr: waits for the old one, then swaps. Nil on success.
    public static func runApply(target: String, pid: Int32, version: String, source: String = Bundle.main.bundlePath, timeout: TimeInterval = 60) -> Error? {
        guard waitForExit(pid, timeout: timeout) else {
            let e = failure("Faemyr did not quit."); ErrorLog.write("Update", e); ErrorLog.flush(); return e
        }
        do { try apply(source: source, target: target, version: version); return nil }
        catch { ErrorLog.write("Update", error); ErrorLog.flush(); return error }
    }

    /// After a successful start: removes the previous app, interrupted copies and the temporary folder.
    public static func cleanUp(bundle: String) {
        let fm = FileManager.default
        let b = (bundle as NSString).standardizingPath
        if b.hasSuffix(".app") {
            let parent = (b as NSString).deletingLastPathComponent
            for name in (try? fm.contentsOfDirectory(atPath: parent)) ?? [] where name == previousName || (name.hasPrefix(stagingPrefix) && name.hasSuffix(".app")) {
                let path = (parent as NSString).appendingPathComponent(name)
                // Only Faemyr bundles; an empty half-copied folder has no Info.plist yet.
                if isFaemyr(path, version: nil) || !fm.fileExists(atPath: path + "/Contents/Info.plist") { try? fm.removeItem(atPath: path) }
            }
        }
        try? fm.removeItem(atPath: downloadFolder)
    }
}
