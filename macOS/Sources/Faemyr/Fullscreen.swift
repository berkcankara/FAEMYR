import SwiftUI
import AppKit
import FaemyrCore

/// Fullscreen player (FullscreenPlayer.cs): artwork + title on the left, large
/// synchronized lyrics on the right, auto-hiding player controls below.
struct FullscreenPlayer: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var controlsVisible = true
    @Local private var lastMove = Date()
    @Local private var previousCover: String?
    @Local private var previousCoverOpacity = 0.0
    @Local private var textOpacity = 1.0
    @Local private var textOffset = 0.0
    @Local private var coverCenter = CGPoint.zero
    @Local private var artFrame = CGRect.zero
    @Local private var lastPointer: CGPoint?
    @Local private var viewHeight: CGFloat = 0
    @Local private var lyricsFrame = CGRect.zero
    let idle = Timer.publish(every: 0.5, on: .main, in: .common).autoconnect()

    var body: some View {
        let t = model.now ?? model.inspected
        GeometryReader { geo in
            let width = geo.size.width, height = geo.size.height
            let showLyrics = model.fullscreenLyrics && t != nil
            let playerHeight = (theme.ui.playerHeight + 40).clamped(160, 240)
            let bodyHeight = max(180, height - 74 - playerHeight - 32)
            let size = (min(bodyHeight - 200 * theme.ui.fontScale / 100, (showLyrics ? width * 0.39 : width * 0.60) - 80)).clamped(140, 580)
            let lyricScale = (width / 1500).clamped(1.1, 1.45) * 1.35
            ZStack {
                FullscreenBackdrop(cover: model.coverPath(t), coverCenter: coverCenter)
                VStack(spacing: 0) {
                    HStack {
                        Spacer()
                        Button { withAnimation(.timingCurve(0.645, 0.045, 0.355, 1, duration: 0.36)) { model.fullscreenLyrics.toggle() } } label: { Icon(name: "lyrics", size: 24, color: showLyrics ? theme.accent : theme.muted) }
                            .buttonStyle(TransportStyle(size: 44)).help(tr("Şarkı sözlerini göster / gizle"))
                        Button { model.fullscreen = false } label: { Icon(name: "fullscreen-exit", size: 24, color: theme.ink) }
                            .buttonStyle(TransportStyle(size: 44)).padding(.leading, 12).help(tr("Tam ekrandan çık (Esc / F11)"))
                    }
                    .padding(.horizontal, 32).padding(.vertical, 12).frame(height: 74)
                    .opacity(controlsVisible ? 1 : 0)
                    HStack(spacing: 0) {
                        VStack(spacing: 0) {
                            ZStack {
                                RoundedRectangle(cornerRadius: theme.cardRadius).fill(theme.surface)
                                Text("♫").font(theme.font(64)).foregroundStyle(theme.muted)
                                Thumb(path: model.coverPath(t), pixels: 1200, radius: theme.cardRadius)
                                // FullscreenTransitions.cs: the previous cover fades out over the new one.
                                if let previousCover { Thumb(path: previousCover, pixels: 1200, radius: theme.cardRadius).opacity(previousCoverOpacity) }
                            }
                            .frame(width: size, height: size)
                            .shadow(color: .black.opacity(0.35), radius: 30, y: 12)
                            .background(GeometryReader { g in
                                let f = g.frame(in: .named("fullscreen"))
                                Color.clear.onAppear { coverCenter = CGPoint(x: f.midX, y: f.midY) }.onChange(of: f) { coverCenter = CGPoint(x: f.midX, y: f.midY) }
                            })
                            VStack(spacing: 0) {
                                Text(t?.title ?? tr("Henüz çalan parça yok")).font(theme.font(38, .bold)).multilineTextAlignment(.center).lineLimit(2).minimumScaleFactor(0.5)
                                if let t { ArtistLinks(names: t.artist, size: 20, color: theme.muted).multilineTextAlignment(.center).lineLimit(2).padding(.top, 8) }
                                if let t { Text(t.quality).font(theme.font(12)).foregroundStyle(theme.muted).padding(.top, 10) }
                            }
                            .frame(width: min(showLyrics ? width * 0.43 : width - 100, 760)).padding(.top, 24)
                            .opacity(textOpacity).offset(y: textOffset)
                        }
                        // FullscreenCentering.cs: with the player hidden, the cover is centered on the whole
                        // screen (the block stays 24 pt inside the edges); measured before the shift.
                        .offset(y: controlsVisible ? 0 : centerShift(artFrame, focusCenter: artFrame.minY + size / 2, height: height))
                        .background(GeometryReader { g in
                            let f = g.frame(in: .named("fullscreen"))
                            Color.clear.onAppear { artFrame = f }.onChange(of: f) { artFrame = f }
                        })
                        .frame(maxWidth: .infinity)
                        .padding(EdgeInsets(top: 0, leading: 16, bottom: 0, trailing: 24))
                        if showLyrics {
                            Group {
                                if !model.lyricLines.isEmpty {
                                    LyricsLines(fontSize: theme.ui.lyricsFontSize * lyricScale, fullscreen: true)
                                } else if let doc = model.lyricsDocument {
                                    ScrollView { Text(doc.instrumental ? tr("Bu kayıt enstrümantal olarak işaretlenmiş.") : doc.plain).font(theme.font((theme.ui.lyricsFontSize - 1) * lyricScale)).foregroundStyle(theme.muted).frame(maxWidth: .infinity, alignment: .leading).padding(.vertical, 120) }
                                        .scrollIndicators(.never)
                                } else {
                                    VStack(alignment: .leading, spacing: 16) {
                                        Text(model.lyricsStatus).font(theme.font(16)).foregroundStyle(theme.muted)
                                        Button(tr("Şarkı sözlerini bul")) { model.fetchLyrics() }.buttonStyle(FButtonStyle()).disabled(model.lyricsBusy)
                                    }.frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
                                }
                            }
                            .frame(maxWidth: .infinity, maxHeight: bodyHeight)
                            .padding(EdgeInsets(top: 0, leading: 24, bottom: 0, trailing: 16))
                            .offset(y: controlsVisible ? 0 : centerShift(lyricsFrame, focusCenter: lyricsFrame.midY, height: height))
                            .background(GeometryReader { g in
                                let f = g.frame(in: .named("fullscreen"))
                                Color.clear.onAppear { lyricsFrame = f }.onChange(of: f) { lyricsFrame = f }
                            })
                            .opacity(textOpacity)
                            .transition(.opacity.combined(with: .offset(x: 40)))
                        }
                    }
                    .padding(EdgeInsets(top: 8, leading: 36, bottom: 24, trailing: 36))
                    .frame(maxWidth: 1800, maxHeight: .infinity)
                    PlayerBar(fullscreen: true)
                        .frame(height: playerHeight)
                        .offset(y: controlsVisible ? 0 : playerHeight + 20)
                        .opacity(controlsVisible ? 1 : 0)
                }
            }
        }
        .background(GeometryReader { g in Color.clear.onAppear { viewHeight = g.size.height }.onChange(of: g.size.height) { viewHeight = g.size.height } })
        .coordinateSpace(name: "fullscreen")
        .ignoresSafeArea()
        .onChange(of: model.coverPath(t)) { old, _ in trackChanged(from: old) }
        .onContinuousHover { phase in
            // FullscreenControlsAutoHide.cs: events raised by layout (the pointer did not move) are ignored;
            // real movement restores the cursor and restarts the idle countdown, and only entering the
            // bottom player region brings the hidden player back.
            guard case .active(let p) = phase else { return }
            defer { lastPointer = p }
            guard let last = lastPointer, hypot(p.x - last.x, p.y - last.y) > 2 else { return }
            lastMove = Date()
            let hotzone = (theme.ui.playerHeight + 40).clamped(160, 240) + 20
            if !controlsVisible && p.y >= viewHeight - hotzone { withAnimation(.timingCurve(0.645, 0.045, 0.355, 1, duration: 0.32)) { controlsVisible = true } }
        }
        .onReceive(idle) { _ in
            // FullscreenControlsAutoHide.cs: hide after 3 s without pointer movement while playing.
            if controlsVisible && model.isPlaying && Date().timeIntervalSince(lastMove) > 3 { withAnimation(.timingCurve(0.645, 0.045, 0.355, 1, duration: 0.32)) { controlsVisible = false } }
            if !controlsVisible { NSCursor.setHiddenUntilMouseMoves(true) }
        }
        .onAppear { if ProcessInfo.processInfo.environment["FAEMYR_SNAPSHOT_FS_HIDDEN"] != nil { controlsVisible = false } }
        .onAppear { if let w = NSApp.keyWindow, !w.styleMask.contains(.fullScreen) { w.toggleFullScreen(nil) } }
        .onDisappear { if let w = NSApp.windows.first(where: { $0.styleMask.contains(.fullScreen) && $0.identifier?.rawValue != "mini" }) { w.toggleFullScreen(nil) } }
    }
}

extension FullscreenPlayer {
    /// Offset that puts `focusCenter` on the screen's vertical center, clamped so `content` stays 24 pt
    /// inside the top and bottom edges (FullscreenCenterOffset).
    func centerShift(_ content: CGRect, focusCenter: CGFloat, height: CGFloat) -> CGFloat {
        guard height > 1, content.height > 1 else { return 0 }
        let target = height / 2 - focusCenter, minimum = 24 - content.minY, maximum = height - 24 - content.minY - content.height
        return minimum <= maximum ? min(max(target, minimum), maximum) : (minimum + maximum) / 2
    }
    /// Track change: the old cover fades out over 650 ms, the title block slides up and fades in with the
    /// lyrics over 480 ms (FullscreenTransitions.cs). Colors crossfade in FullscreenBackdrop.
    func trackChanged(from old: String?) {
        guard !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else { previousCover = nil; return }
        previousCover = old; previousCoverOpacity = old == nil ? 0 : 1
        textOpacity = 0; textOffset = 12
        withAnimation(.timingCurve(0.645, 0.045, 0.355, 1, duration: 0.65)) { previousCoverOpacity = 0 } completion: { if previousCoverOpacity == 0 { previousCover = nil } }
        withAnimation(.timingCurve(0.215, 0.61, 0.355, 1, duration: 0.48)) { textOpacity = 1; textOffset = 0 }
    }
}

/// Album gradient, crossfading previous gradient, three music-reactive lights and the loudness shade
/// (FullscreenAura.cs, FullscreenAmbience.cs). Analysis reads the scope buffer only.
struct FullscreenBackdrop: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    let cover: String?
    let coverCenter: CGPoint
    @Local private var stops: [RGBA] = []
    @Local private var previousStops: [RGBA] = []
    @Local private var previousOpacity = 0.0
    @Local private var lights: [RGBA] = []
    @Local private var motion = AuraMotion()
    var body: some View {
        let light = model.themeId == "light"
        let fallback = theme.palette["Accent"]
        let current = stops.isEmpty ? FullscreenPalette.gradient(nil, light: light, fallback: theme.palette["Canvas"]) : stops
        let lightColors = lights.isEmpty ? [fallback, fallback, fallback].map { FullscreenPalette.auraColor($0, light: light) } : lights
        let reduce = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        GeometryReader { geo in
            ZStack {
                gradient(current)
                if previousOpacity > 0 && !previousStops.isEmpty { gradient(previousStops).opacity(previousOpacity) }
                TimelineView(.animation(minimumInterval: 1.0 / 60, paused: reduce || (!model.isPlaying && motion.aura.settled && motion.ambience.opacity == 0))) { tl in
                    let f = motion.advance(model, now: tl.date, light: light, reduce: reduce)
                    let w = geo.size.width, h = geo.size.height, size = min(w, h)
                    let c = coverCenter == .zero ? CGPoint(x: w * 0.3, y: h * 0.5) : coverCenter
                    let centers = [CGPoint(x: c.x + f.driftX * w, y: c.y + f.driftY * h),
                                   CGPoint(x: w * 0.80 - f.driftX * w * 0.6, y: h * 0.24 + f.driftY * h),
                                   CGPoint(x: w * 0.58 + f.driftY * w * 0.5, y: h * 0.86 - f.driftX * h * 0.5)]
                    let diameters = [size * 1.25, size * 1.0, size * 0.85]
                    let scales = [f.primaryScale, f.secondaryScale, f.accentScale], opacities = [f.primaryOpacity, f.secondaryOpacity, f.accentOpacity]
                    ZStack {
                        ForEach(0..<3, id: \.self) { i in
                            let col = Color(lightColors[i])
                            Circle()
                                .fill(RadialGradient(stops: [.init(color: col.opacity(0.85), location: 0), .init(color: col.opacity(0.38), location: 0.45), .init(color: col.opacity(0), location: 1)],
                                                     center: .center, startRadius: 0, endRadius: diameters[i] / 2))
                                .frame(width: diameters[i], height: diameters[i])
                                .scaleEffect(scales[i])
                                .position(centers[i])
                                .opacity(opacities[i])
                        }
                        Color.black.opacity(motion.ambience.opacity)
                    }
                    .drawingGroup()
                }
                .allowsHitTesting(false)
            }
            .clipped()
        }
        .task(id: cover) { await loadColors(light: light) }
        .onChange(of: model.themeId) { Task { await loadColors(light: model.themeId == "light") } }
    }
    func gradient(_ s: [RGBA]) -> some View {
        LinearGradient(stops: [.init(color: Color(s[0]), location: 0), .init(color: Color(s[1]), location: 0.58), .init(color: Color(s[2]), location: 1)],
                       startPoint: .topLeading, endPoint: .bottomTrailing)
    }
    /// Track changes crossfade colors over 900 ms; entering fullscreen shows them at once.
    func loadColors(light: Bool) async {
        var dominant: (RGBA, RGBA)?
        if let p = cover, let img = await ImageCache.shared.load(p, 256), let cg = img.cgImage(forProposedRect: nil, context: nil, hints: nil) {
            dominant = await Task.detached { FullscreenPalette.dominant(cg) }.value
        }
        let next = FullscreenPalette.gradient(dominant, light: light, fallback: theme.palette["Canvas"])
        let accent = theme.palette["Accent"]
        let (first, second) = dominant ?? (accent, accent)
        let mixed = RGBA(UInt8((Int(first.r) + Int(second.r)) / 2), UInt8((Int(first.g) + Int(second.g)) / 2), UInt8((Int(first.b) + Int(second.b)) / 2))
        let nextLights = [first, second, mixed].map { FullscreenPalette.auraColor($0, light: light) }
        let animate = !stops.isEmpty && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        if animate {
            previousStops = stops; previousOpacity = 1; stops = next
            withAnimation(.timingCurve(0.645, 0.045, 0.355, 1, duration: 0.9)) { previousOpacity = 0; lights = nextLights }
        } else { stops = next; lights = nextLights; previousOpacity = 0 }
    }
}

/// Per-frame analysis state kept outside SwiftUI's observation so stepping it does not re-render the page.
final class AuraMotion {
    let aura = FullscreenAura()
    let ambience = FullscreenAmbience()
    var last: Date?
    func advance(_ model: AppModel, now: Date, light: Bool, reduce: Bool) -> AuraFrame {
        let seconds = last.map { now.timeIntervalSince($0) } ?? 1.0 / 30; last = now
        let playing = model.audio.isPlaying && !reduce
        var bands = AuraBands(), energy = 0.0
        if playing {
            let rate = model.audio.scope.sampleRate
            let s = model.audio.scope.latest(Int((rate * 0.08).rounded(.up)).clamped(128, 16384))
            energy = FullscreenAmbience.energy(s.left, s.right, channels: 2)
            bands = FullscreenAura.bands(s.left, s.right, channels: 2, sampleRate: Int(s.rate))
        }
        ambience.step(energy, playing: playing, light: light, seconds: seconds)
        if reduce { aura.reset(); ambience.reset(); return aura.frame }
        return aura.step(bands, playing: playing, light: light, seconds: seconds)
    }
}

// MARK: - Mini player (MiniPlayerWindow.cs)

@MainActor final class MiniPlayerController: NSObject, NSWindowDelegate {
    static let shared = MiniPlayerController()
    var window: NSPanel?
    func toggle(_ model: AppModel) {
        if let w = window, w.isVisible { w.orderOut(nil); model.showMiniPlayer = false; return }
        if window == nil {
            let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 430, height: 196), styleMask: [.titled, .closable, .resizable, .fullSizeContentView, .nonactivatingPanel], backing: .buffered, defer: false)
            panel.identifier = NSUserInterfaceItemIdentifier("mini")
            panel.titlebarAppearsTransparent = true; panel.titleVisibility = .hidden; panel.isMovableByWindowBackground = true
            panel.standardWindowButton(.miniaturizeButton)?.isHidden = true; panel.standardWindowButton(.zoomButton)?.isHidden = true
            panel.minSize = NSSize(width: 350, height: 190); panel.title = "Faemyr — " + tr("Mini oynatıcı")
            panel.isFloatingPanel = false; panel.hidesOnDeactivate = false; panel.delegate = self
            panel.contentView = NSHostingView(rootView: MiniPlayerView().environment(model).environment(\.theme, model.theme))
            panel.setFrameAutosaveName("FaemyrMini")
            if !panel.setFrameUsingName("FaemyrMini") { panel.center() }
            window = panel
        }
        window?.makeKeyAndOrderFront(nil); model.showMiniPlayer = true
    }
    func windowWillClose(_ notification: Notification) {}
}

struct MiniPlayerView: View {
    @Environment(AppModel.self) var model
    @Local private var pinned = false
    @Local private var expanded = false
    var body: some View {
        let theme = model.theme
        let t = model.now
        GeometryReader { geo in
            ZStack(alignment: .bottom) {
                theme.surface
                if expanded {
                    Thumb(path: model.coverPath(t), pixels: 1024, radius: 0)
                    LinearGradient(colors: [.clear, .black.opacity(0.75)], startPoint: .center, endPoint: .bottom)
                }
                VStack(spacing: 0) {
                    HStack(spacing: 12) {
                        if !expanded {
                            let size = (min(geo.size.width * 0.2, geo.size.height - 110)).clamped(76, 128)
                            ZStack { RoundedRectangle(cornerRadius: 10).fill(theme.control); Icon(name: "music", size: 32, color: theme.muted); Thumb(path: model.coverPath(t), pixels: 300, radius: 10) }
                                .frame(width: size, height: size).onTapGesture { expanded = true }
                        }
                        VStack(alignment: .leading, spacing: 5) {
                            Text(t?.title ?? tr("Henüz çalan parça yok")).font(.system(size: (geo.size.width / 28).clamped(15, 22), weight: .semibold)).lineLimit(1)
                            if let t { ArtistLinks(names: t.artist, size: (geo.size.width / 35).clamped(12, 16), color: expanded ? Color(red: 0.93, green: 0.93, blue: 0.96) : theme.muted).lineLimit(1) }
                        }
                        Spacer(minLength: 0)
                    }
                    .padding(.top, expanded ? 0 : 12)
                    Spacer(minLength: 8)
                    HStack(spacing: 4) {
                        Button { model.toggleShuffle() } label: { ToggleGlyph(icon: "shuffle", active: model.shuffle).scaleEffect(0.75) }.buttonStyle(TransportStyle(size: 28))
                        Button { Task { await model.previous() } } label: { Icon(name: "previous", size: 14, color: theme.ink) }.buttonStyle(TransportStyle(size: 28))
                        Button { Task { await model.togglePlayback() } } label: { Icon(name: model.isPlaying ? "pause" : "play", size: 21, color: theme.onAccent) }
                            .buttonStyle(TransportStyle(size: 42, fill: theme.accent)).padding(.horizontal, 5)
                        Button { Task { await model.advance(natural: false) } } label: { Icon(name: "next", size: 14, color: theme.ink) }.buttonStyle(TransportStyle(size: 28))
                        Button { model.cycleRepeat() } label: { ToggleGlyph(icon: "repeat", active: model.repeatMode != .off).scaleEffect(0.75) }.buttonStyle(TransportStyle(size: 28))
                        Spacer(minLength: 8)
                        if geo.size.width >= 350 {
                            Button { model.toggleMute() } label: { Icon(name: model.playerPrefs.muted ? "muted" : "volume", size: 16, color: theme.muted) }.buttonStyle(TransportStyle(size: 28))
                            SeekBar(value: model.playerPrefs.muted ? 0 : model.playerPrefs.volume * 100, maximum: 100, onChange: { model.setVolume($0 / 100) }, onCommit: { model.setVolume($0 / 100); model.playerPrefs.save() }).frame(width: 78)
                        }
                    }
                    MiniSeek().padding(.top, 6)
                }
                .padding(14)
                .frame(height: expanded ? 180 : nil)
            }
            .overlay(alignment: .topTrailing) {
                HStack(spacing: 4) {
                    Button { pinned.toggle(); MiniPlayerController.shared.window?.level = pinned ? .floating : .normal } label: { Icon(name: "pin", size: 14, color: pinned ? theme.accent : theme.ink) }
                        .buttonStyle(TransportStyle(size: 30)).help(tr("Her zaman üstte"))
                    Button { MiniPlayerController.shared.window?.orderOut(nil); model.showMiniPlayer = false; NSApp.activate(ignoringOtherApps: true) } label: { Icon(name: "fullscreen", size: 14, color: theme.ink) }
                        .buttonStyle(TransportStyle(size: 30)).help(tr("Ana pencereye dön"))
                }.padding(12)
            }
            .overlay(alignment: .topLeading) {
                if expanded { Button { expanded = false } label: { Icon(name: "fullscreen-exit", size: 14, color: .white) }.buttonStyle(TransportStyle(size: 30)).padding(12) }
            }
        }
        .foregroundStyle(expanded ? .white : theme.ink)
        .environment(\.theme, theme)
        .ignoresSafeArea()
    }
}

/// Position-only subview so the mini player's other controls are not rebuilt on every tick.
struct MiniSeek: View {
    @Environment(AppModel.self) var model
    var body: some View { SeekBar(value: model.position, maximum: max(1, model.duration), onChange: { _ in }, onCommit: { model.seek($0) }) }
}
