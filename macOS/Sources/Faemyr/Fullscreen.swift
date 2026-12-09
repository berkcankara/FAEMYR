import SwiftUI
import AppKit
import FaemyrCore

/// Fullscreen player (FullscreenPlayer.cs): artwork + title on the left, large
/// synchronized lyrics on the right, auto-hiding player controls below.
struct FullscreenPlayer: View {
    @Environment(AppModel.self) var model
    @Environment(\.accessibilityReduceMotion) var reduceMotion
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
    /// The pointer has rested (the cursor is hidden); over the visualizer the top buttons leave with it.
    @Local private var cursorIdle = false
    @Local private var visualizer = VisualizerHandle()
    @Local private var sceneName = ""
    @Local private var sceneTrigger = 0
    @Local private var titleTrigger = 0
    @Local private var titlePath: String?
    @Local private var keys: Any?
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
            let vizOn = model.ui.fullscreenVisualizer, glass = model.ui.fullscreenGlass
            let vizLyrics = vizOn && model.ui.fullscreenVisualizerLyrics && model.now != nil
            // Over the visualizer the top buttons leave with the cursor; otherwise they follow the player.
            let topVisible = vizOn ? !cursorIdle : controlsVisible
            ZStack {
                if !vizOn { FullscreenBackdrop(cover: model.coverPath(t), coverCenter: coverCenter).transition(.opacity) }
                if vizOn {
                    VisualizerSurface(playing: model.isPlaying, onScene: sceneChanged, hostRef: { visualizer.host = $0 })
                        .transition(.opacity)
                    visualizerTitle(t).allowsHitTesting(false)
                    Text(sceneName).font(theme.font(15)).foregroundStyle(.white).shadow(color: .black.opacity(0.8), radius: 5)
                        .keyframeAnimator(initialValue: 0.0, trigger: sceneTrigger) { c, v in c.opacity(v) } keyframes: { _ in
                            LinearKeyframe(0.9, duration: 0.4); LinearKeyframe(0.9, duration: 1.6); LinearKeyframe(0, duration: 1)
                        }
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                        .padding(EdgeInsets(top: 30, leading: 36, bottom: 0, trailing: 0)).allowsHitTesting(false)
                }
                VStack(spacing: 0) {
                    HStack {
                        Spacer()
                        HStack(spacing: 0) {
                        Button { toggleVisualizer() } label: { Icon(name: "visualizer", size: 24, color: vizOn ? theme.accent : theme.muted) }
                            .buttonStyle(TransportStyle(size: 44)).padding(.trailing, 12)
                            .help(vizOn ? tr("Kapak ve şarkı sözlerine dön") : tr("Görselleştiriciyi göster") + " · " + tr("Sahne: tıkla veya ← →")).accessibilityLabel(vizOn ? tr("Kapak ve şarkı sözlerine dön") : tr("Görselleştiriciyi göster") + " · " + tr("Sahne: tıkla veya ← →"))
                            .accessibilityLabel(vizOn ? tr("Kapak ve şarkı sözlerine dön") : tr("Görselleştiriciyi göster"))
                        Button { toggleGlass() } label: { Icon(name: "glass", size: 24, color: glass ? theme.accent : theme.muted) }
                            .buttonStyle(TransportStyle(size: 44)).padding(.trailing, 12)
                            .help(glass ? tr("Klasik tam ekran görünümüne geç") : tr("Cam görünümüne geç")).accessibilityLabel(glass ? tr("Klasik tam ekran görünümüne geç") : tr("Cam görünümüne geç"))
                            .accessibilityLabel(glass ? tr("Klasik tam ekran görünümüne geç") : tr("Cam görünümüne geç")).accessibilityValue(glass ? tr("Cam") : tr("Klasik"))
                        Button { toggleLyrics() } label: { Icon(name: "lyrics", size: 24, color: (vizOn ? vizLyrics : showLyrics) ? theme.accent : theme.muted) }
                            .buttonStyle(TransportStyle(size: 44))
                            .help(vizOn ? (model.ui.fullscreenVisualizerLyrics ? tr("Yandaki şarkı sözlerini gizle") : tr("Şarkı sözlerini görselleştiricinin yanında göster")) : tr("Şarkı sözlerini göster / gizle")).accessibilityLabel(vizOn ? (model.ui.fullscreenVisualizerLyrics ? tr("Yandaki şarkı sözlerini gizle") : tr("Şarkı sözlerini görselleştiricinin yanında göster")) : tr("Şarkı sözlerini göster / gizle"))
                        Button { model.fullscreen = false } label: { Icon(name: "fullscreen-exit", size: 24, color: theme.ink) }
                            .buttonStyle(TransportStyle(size: 44)).padding(.leading, 12).help(tr("Tam ekrandan çık (Esc / F11)")).accessibilityLabel(tr("Tam ekrandan çık (Esc / F11)"))
                        }
                        // Over the visualizer the buttons sit on glass so they stay visible on any scene.
                        .padding(vizOn ? 5 : 0)
                        .modifier(TopButtonsGlass(on: vizOn, light: model.themeId == "light"))
                    }
                    .padding(.horizontal, vizOn ? 27 : 32).padding(.vertical, vizOn ? 7 : 12).frame(height: 74)
                    .opacity(topVisible ? 1 : 0).allowsHitTesting(topVisible)
                    .animation(.easeInOut(duration: topVisible ? 0.18 : 0.42), value: topVisible)
                    ZStack {
                    if vizLyrics {
                        FrostedLyrics(fontSize: theme.ui.lyricsFontSize * lyricScale, content: lyricsContent(lyricScale))
                            .frame(width: (width * 0.36).clamped(360, 640), height: bodyHeight)
                            .frame(maxWidth: .infinity, alignment: .trailing)
                            .padding(EdgeInsets(top: 8, leading: 36, bottom: 24, trailing: 36))
                            .transition(.opacity)
                    }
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
                            lyricsContent(lyricScale)
                            .frame(maxWidth: .infinity, maxHeight: bodyHeight)
                            .padding(EdgeInsets(top: 0, leading: 24, bottom: 0, trailing: 16))
                            .offset(y: controlsVisible ? 0 : centerShift(lyricsFrame, focusCenter: lyricsFrame.midY, height: height))
                            .background(GeometryReader { g in
                                let f = g.frame(in: .named("fullscreen"))
                                Color.clear.onAppear { lyricsFrame = f }.onChange(of: f) { lyricsFrame = f }
                            })
                            .opacity(textOpacity)
                            .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(x: 40)))
                        }
                    }
                    .padding(EdgeInsets(top: 8, leading: 36, bottom: 24, trailing: 36))
                    .frame(maxWidth: 1800, maxHeight: .infinity)
                    .opacity(vizOn ? 0 : 1).allowsHitTesting(!vizOn)
                    }
                    .frame(maxHeight: .infinity)
                    PlayerBar(fullscreen: true)
                        .environment(\.fullscreenGlass, glass).environment(\.fullscreenGlassBright, vizOn)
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
            lastMove = Date(); if cursorIdle { cursorIdle = false }
            let hotzone = (theme.ui.playerHeight + 40).clamped(160, 240) + 20
            if !controlsVisible && p.y >= viewHeight - hotzone { withAnimation(.timingCurve(0.645, 0.045, 0.355, 1, duration: 0.32)) { controlsVisible = true } }
        }
        .onReceive(idle) { _ in
            // FullscreenControlsAutoHide.cs: after 3 s without pointer movement while playing the cursor
            // hides; the classic style also slides the player away, the glass style keeps it on screen.
            let resting = model.isPlaying && Date().timeIntervalSince(lastMove) > 3
            if resting && !cursorIdle { cursorIdle = true }
            if resting && controlsVisible && !model.ui.fullscreenGlass { withAnimation(.timingCurve(0.645, 0.045, 0.355, 1, duration: 0.32)) { controlsVisible = false } }
            if cursorIdle || !controlsVisible { NSCursor.setHiddenUntilMouseMoves(true) }
        }
        .onAppear { if ProcessInfo.processInfo.environment["FAEMYR_SNAPSHOT_FS_HIDDEN"] != nil { controlsVisible = false } }
        .onAppear { installKeys() }
        .onDisappear { if let keys { NSEvent.removeMonitor(keys) }; keys = nil }
        .onChange(of: (model.now ?? model.inspected)?.path) { if model.ui.fullscreenVisualizer { showTitle() } }
        .onAppear { FullscreenWindowState.enter(model) }
        .onDisappear { FullscreenWindowState.leave() }
    }
}

/// The main window around the fullscreen player. Windows returns the window to its previous state and size when
/// fullscreen ends, so here: native fullscreen is entered only if the window was not already in it and left only
/// then; leaving it another way (Esc, the green button, ⌃⌘F) closes the player too; and the frame from before
/// fullscreen is put back whenever the window leaves native fullscreen (a zoomed window comes back zoomed, a
/// normal one at its own size).
@MainActor enum FullscreenWindowState {
    private static weak var window: NSWindow?
    private static weak var model: AppModel?
    private(set) static var enteredByPlayer = false
    private static var saved: [ObjectIdentifier: NSRect] = [:]
    private static var watched = Set<ObjectIdentifier>()

    static func enter(_ m: AppModel) {
        model = m
        guard let w = NSApp.keyWindow ?? NSApp.mainWindow else { return }
        watch(w); window = w
        enteredByPlayer = !w.styleMask.contains(.fullScreen)
        if enteredByPlayer { w.toggleFullScreen(nil) }
    }
    static func leave() {
        let ours = enteredByPlayer; enteredByPlayer = false
        guard ours, let w = window, w.styleMask.contains(.fullScreen) else { return }
        w.toggleFullScreen(nil)
    }
    /// Called for the main window as soon as it exists, so the green button is covered too.
    static func watch(_ w: NSWindow) {
        let id = ObjectIdentifier(w)
        guard watched.insert(id).inserted else { return }
        let nc = NotificationCenter.default
        _ = nc.addObserver(forName: NSWindow.willEnterFullScreenNotification, object: w, queue: .main) { _ in
            MainActor.assumeIsolated { saved[id] = w.frame }
        }
        _ = nc.addObserver(forName: NSWindow.didExitFullScreenNotification, object: w, queue: .main) { _ in
            MainActor.assumeIsolated {
                if let frame = saved.removeValue(forKey: id), w.frame != frame { w.setFrame(frame, display: true) }
                if w === window, enteredByPlayer { enteredByPlayer = false; model?.fullscreen = false }
            }
        }
        _ = nc.addObserver(forName: NSWindow.willCloseNotification, object: w, queue: .main) { _ in
            MainActor.assumeIsolated { watched.remove(id); saved[id] = nil }
        }
    }
}

struct TopButtonsGlass: ViewModifier {
    let on: Bool, light: Bool
    func body(content: Content) -> some View {
        if on { content.modifier(GlassModule(light: light)).environment(\.fullscreenGlassBright, true) } else { content }
    }
}

extension FullscreenPlayer {
    @ViewBuilder func lyricsContent(_ lyricScale: Double) -> some View {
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

    /// The track appears in the middle over the visualizer, then fades away (5.6 s), as in classic visualizers.
    func visualizerTitle(_ t: Track?) -> some View {
        VStack(spacing: 10) {
            Text(t?.title ?? "").font(theme.font(46, .bold)).multilineTextAlignment(.center)
            Text(t?.artist ?? "").font(theme.font(22)).foregroundStyle(.white.opacity(0.88)).multilineTextAlignment(.center)
        }
        .foregroundStyle(.white).frame(maxWidth: 1100).shadow(color: .black.opacity(0.75), radius: 9)
        .keyframeAnimator(initialValue: TitleFade(), trigger: titleTrigger) { c, v in c.opacity(v.opacity).offset(y: v.y) } keyframes: { _ in
            KeyframeTrack(\.opacity) { CubicKeyframe(1, duration: 0.7); LinearKeyframe(1, duration: 3.5); CubicKeyframe(0, duration: 1.4) }
            KeyframeTrack(\.y) { LinearKeyframe(-10, duration: 5.6) }
        }
    }
    func showTitle() {
        let path = (model.now ?? model.inspected)?.path
        guard path != nil, !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else { return }
        titlePath = path; titleTrigger += 1
    }
    func sceneChanged(_ index: Int) {
        guard VisualizerScene.all.indices.contains(index), !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else { return }
        sceneName = tr(VisualizerScene.all[index].name); sceneTrigger += 1
    }

    func toggleVisualizer() {
        let on = !model.ui.fullscreenVisualizer
        withAnimation(.easeInOut(duration: on ? 0.5 : 0.4)) { model.rememberFullscreen { $0.fullscreenVisualizer = on } }
        if on { showTitle() }
    }
    func toggleGlass() {
        let glass = !model.ui.fullscreenGlass
        withAnimation(.easeInOut(duration: 0.3)) {
            model.rememberFullscreen { $0.fullscreenStyle = glass ? "glass" : "classic" }
            // The glass style keeps the player on screen.
            if glass { controlsVisible = true }
        }
    }
    func toggleLyrics() {
        withAnimation(.timingCurve(0.645, 0.045, 0.355, 1, duration: 0.32)) {
            if model.ui.fullscreenVisualizer { let on = !model.ui.fullscreenVisualizerLyrics; model.rememberFullscreen { $0.fullscreenVisualizerLyrics = on } }
            else { model.fullscreenLyrics.toggle() }
        }
    }
    /// ← and → change the scene while the visualizer is shown; any key brings the top buttons back.
    func installKeys() {
        guard keys == nil else { return }
        let handle = visualizer
        keys = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [self] e in
            lastMove = Date(); if cursorIdle { cursorIdle = false }
            guard model.fullscreen, model.ui.fullscreenVisualizer, let host = handle.host,
                  e.modifierFlags.intersection([.command, .option, .control, .shift]).isEmpty, e.keyCode == 123 || e.keyCode == 124,
                  !(e.window?.firstResponder is NSText) else { return e }
            if e.keyCode == 124 { host.next() } else { host.previous() }
            return nil
        }
    }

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
            if !Snapshot.running { panel.setFrameAutosaveName("FaemyrMini") }
            if Snapshot.running || !panel.setFrameUsingName("FaemyrMini") { panel.center() }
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
                        Button { model.toggleShuffle() } label: { ToggleGlyph(icon: "shuffle", active: model.shuffle).scaleEffect(0.75) }.buttonStyle(TransportStyle(size: 28)).help(tr("Karışık çalma")).accessibilityLabel(tr("Karışık çalma"))
                        Button { Task { await model.previous() } } label: { Icon(name: "previous", size: 14, color: theme.ink) }.buttonStyle(TransportStyle(size: 28)).help(tr("Önceki parça")).accessibilityLabel(tr("Önceki parça"))
                        Button { Task { await model.togglePlayback() } } label: { Icon(name: model.isPlaying ? "pause" : "play", size: 21, color: theme.onAccent) }.help((model.isPlaying ? tr("Duraklat") : tr("Oynat"))).accessibilityLabel((model.isPlaying ? tr("Duraklat") : tr("Oynat")))
                            .buttonStyle(TransportStyle(size: 42, fill: theme.accent)).padding(.horizontal, 5)
                        Button { Task { await model.advance(natural: false) } } label: { Icon(name: "next", size: 14, color: theme.ink) }.buttonStyle(TransportStyle(size: 28)).help(tr("Sonraki parça")).accessibilityLabel(tr("Sonraki parça"))
                        Button { model.cycleRepeat() } label: { ToggleGlyph(icon: "repeat", active: model.repeatMode != .off).scaleEffect(0.75) }.buttonStyle(TransportStyle(size: 28)).help(tr("Tekrar")).accessibilityLabel(tr("Tekrar"))
                        Spacer(minLength: 8)
                        if geo.size.width >= 350 {
                            Button { model.toggleMute() } label: { Icon(name: model.playerPrefs.muted ? "muted" : "volume", size: 16, color: theme.muted) }.buttonStyle(TransportStyle(size: 28)).help((model.playerPrefs.muted ? tr("Sesi aç") : tr("Sesi kapat"))).accessibilityLabel((model.playerPrefs.muted ? tr("Sesi aç") : tr("Sesi kapat")))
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
                        .buttonStyle(TransportStyle(size: 30)).help(tr("Her zaman üstte")).accessibilityLabel(tr("Her zaman üstte"))
                    Button { MiniPlayerController.shared.window?.orderOut(nil); model.showMiniPlayer = false; NSApp.activate(ignoringOtherApps: true) } label: { Icon(name: "fullscreen", size: 14, color: theme.ink) }
                        .buttonStyle(TransportStyle(size: 30)).help(tr("Ana pencereye dön")).accessibilityLabel(tr("Ana pencereye dön"))
                }.padding(12)
            }
            .overlay(alignment: .topLeading) {
                if expanded { Button { expanded = false } label: { Icon(name: "fullscreen-exit", size: 14, color: .white) }.buttonStyle(TransportStyle(size: 30)).padding(12).help(tr("Küçült")).accessibilityLabel(tr("Küçült")) }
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
