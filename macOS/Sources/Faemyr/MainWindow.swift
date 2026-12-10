import SwiftUI
import AppKit
import CoreImage
import FaemyrCore

struct MainWindowView: View {
    @Environment(AppModel.self) var model
    @Environment(\.accessibilityReduceMotion) var systemReduceMotion
    var reduceMotion: Bool { systemReduceMotion || SystemA11y.forced("motion") }
    @FocusState private var pane: Pane?
    func hidden(_ k: String) -> Bool { (ProcessInfo.processInfo.environment["FAEMYR_SNAPSHOT_HIDE"] ?? "").contains(k) }
    var body: some View {
        let theme = model.theme
        ZStack {
            VStack(spacing: 0) {
                TitleBar().frame(height: 44)
                HStack(spacing: 0) {
                    if !hidden("sidebar") { Sidebar().frame(width: theme.ui.sidebarWidth).pane(.sidebar, $pane, label: tr("Kenar çubuğu"), theme: theme) }
                    if !hidden("main") { MainContent().frame(minWidth: 500, maxWidth: .infinity, maxHeight: .infinity).pane(.main, $pane, label: tr("İçerik"), theme: theme) } else { Spacer() }
                    if model.ui.showRightPanel && !hidden("detail") { DetailPanel().frame(width: model.panel.width).pane(.detail, $pane, label: tr("Sağ panel"), theme: theme).transition(reduceMotion ? .opacity : .move(edge: .trailing)) }
                }
                .frame(minHeight: 0, maxHeight: .infinity)
                .clipped()
                if !hidden("player") { PlayerBar().pane(.player, $pane, label: tr("Oynatıcı"), theme: theme) }
            }
            if model.searchPanelOpen && !model.fullscreen {
                SearchPanel()
                    .padding(.leading, 76 + 46 + 4).padding(.top, 44 + 2)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                    .transition(.opacity)
            }
            if model.fullscreen { FullscreenPlayer().transition(.opacity) }
        }
        .onReceive(NSWorkspace.shared.notificationCenter.publisher(for: NSWorkspace.accessibilityDisplayOptionsDidChangeNotification)) { _ in model.applyAppearance() }
        .onReceive(NotificationCenter.default.publisher(for: .faemyrCyclePane)) { n in
            guard !model.fullscreen else { return }
            let order = Pane.allCases.filter { $0 != .detail || model.ui.showRightPanel }
            let back = (n.userInfo?["back"] as? Bool) ?? false
            let i = pane.flatMap { order.firstIndex(of: $0) } ?? (back ? 0 : order.count - 1)
            pane = order[(i + (back ? order.count - 1 : 1)) % order.count]
        }
        .animation(.easeOut(duration: 0.15), value: model.searchPanelOpen)
        .background { ZStack { theme.c("WorkspaceSurface"); PageBackdrop() }.ignoresSafeArea() }
        .environment(\.theme, theme)
        .foregroundStyle(theme.ink)
        .font(theme.font(14))
        .frame(minWidth: 1120, minHeight: 720)
        .ignoresSafeArea()
        .background(WindowConfigurator(background: NSColor(theme.c("WorkspaceSurface"))))
        .animation(.easeInOut(duration: 0.3), value: model.ui.showRightPanel)
        .animation(.easeInOut(duration: 0.25), value: model.fullscreen)
    }
}

// MARK: - Title bar (TopBar.cs)

struct TitleBar: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var expanded = false
    @Local private var hovering = false
    /// AppKit hands the first text field focus when the window opens; only a click (while hovering) or ⌘F may focus search.
    @Local private var focusArmed = false
    @Local private var titleWidth: Double = 1440
    @FocusState private var searchFocused: Bool

    var prompt: String {
        guard expanded else { return tr("Bul") }
        switch model.view {
        case "albums": return tr("hangi albümü arıyorsun?")
        case "artists": return tr("hangi sanatçıyı arıyorsun?")
        case "playlists": return tr("hangi listeyi arıyorsun?")
        case "favorites": return tr("favorilerinde ne arıyorsun?")
        case "artist": return tr("sanatçının hangi albümünü arıyorsun?")
        default: return tr("hangi parçayı arıyorsun?")
        }
    }

    /// Collapsed search ends on the sidebar panel's right edge (traffic lights 76 + back 46 + gap 4, sidebar inset 8).
    var expandedSearch: Double { max(collapsedSearch, (titleWidth * 0.25).clamped(220, 300)) }
    var collapsedSearch: Double { max(72, theme.ui.sidebarWidth - 8 - 126) }

    var body: some View {
        @Bindable var model = model
        ZStack {
            WindowDragArea()
                .background(GeometryReader { g in Color.clear.onAppear { titleWidth = g.size.width }.onChange(of: g.size.width) { titleWidth = g.size.width } })
            HStack(spacing: 0) {
                Color.clear.frame(width: 76) // traffic lights
                Button { model.navigateBack() } label: { Icon(name: "back", size: 21, color: theme.c("CaptionInk")) }
                    .buttonStyle(CaptionButtonStyle()).disabled(model.navigationHistory.isEmpty).help(tr("Geri") + " · ⌘[").accessibilityLabel(tr("Geri") + " · ⌘[")
                ZStack(alignment: .topTrailing) {
                    HStack(spacing: 0) {
                        Icon(name: "search", size: 18, color: theme.muted).padding(.leading, 10).padding(.trailing, 12)
                        TextField("", text: $model.search, prompt: Text(prompt).foregroundStyle(theme.muted.opacity(0.65)))
                            .textFieldStyle(.plain).font(theme.font(13)).foregroundStyle(theme.ink)
                            .focused($searchFocused)
                            .onChange(of: model.search) { model.searchHighlight = -1; model.searchChanged() }
                            .onSubmit { model.searchWork?.cancel(); if !model.searchPanelOpen || model.searchResultsQuery != model.search.trimmingCharacters(in: .whitespaces) { model.updateSearchResults() }; model.openHighlightedSearchRow() }
                            .onKeyPress(.downArrow) { model.moveSearchHighlight(1) ? .handled : .ignored }
                            .onKeyPress(.upArrow) { model.moveSearchHighlight(-1) ? .handled : .ignored }
                            .onExitCommand {
                                if model.searchPanelOpen && model.searchHighlight >= 0 { model.searchHighlight = -1; return }
                                model.closeSearchResults(); model.search = ""; searchFocused = false; NSApp.keyWindow?.makeFirstResponder(nil)
                            }
                        if !model.search.isEmpty && expanded {
                            Button { model.search = ""; model.closeSearchResults() } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(theme.muted) }.buttonStyle(.plain).padding(.trailing, 8)
                        }
                    }
                    .frame(width: expanded ? expandedSearch : collapsedSearch, height: 34)
                    .animation(.easeOut(duration: 0.16), value: expanded)
                    .overlay(RoundedRectangle(cornerRadius: theme.buttonRadius).strokeBorder(theme.c("CaptionInk"), lineWidth: 1))
                    .contentShape(Rectangle())
                    .onTapGesture { searchFocused = true }
                }
                .padding(.leading, 4)
                .help(tr("Parça, albüm veya sanatçı ara"))
                .onHover { h in hovering = h; updateExpanded() }
                .onChange(of: searchFocused) {
                    updateExpanded()
                    model.searchFocused = searchFocused
                    if searchFocused { model.showSearchResults() }
                }
                .onChange(of: model.searchPanelOpen) { updateExpanded() }
                .background(GeometryReader { g in Color.clear.onAppear { model.searchBoxFrame = g.frame(in: .global) }.onChange(of: g.frame(in: .global)) { model.searchBoxFrame = g.frame(in: .global) } })
                Spacer(minLength: 16)
                if let v = model.availableUpdate {
                    UpdateBadge(version: v, progress: model.updateProgress, install: model.updateMethod == .install) { Task { await model.startUpdate() } }
                        .padding(.trailing, 10)
                }
                Button { togglePanel() } label: {
                    Image(systemName: "sidebar.right").font(.system(size: 15, weight: .regular)).foregroundStyle(theme.c("CaptionInk"))
                }
                .buttonStyle(ToolbarIconStyle()).help(tr(model.ui.showRightPanel ? "Sağ paneli gizle" : "Sağ paneli göster"))
                .padding(.trailing, 12)
            }
            // Centred on the window, not between the search box and the panel button. The reserve uses the
            // expanded search width so widening the search never moves or resizes the title (TopBar.cs).
            if !model.ui.showRightPanel, let now = model.now {
                let reserve = 76 + 46 + 4 + expandedSearch
                VStack(spacing: 1) {
                    Text(now.title).font(theme.font(13, .semibold)).lineLimit(1)
                    ArtistLinks(names: now.artist, size: 11, color: theme.muted).lineLimit(1)
                }
                .frame(width: max(0, min(520, titleWidth - 2 * reserve - 32)))
                .help(now.title + "\n" + now.artist)
            }
        }
        .onReceive(NotificationCenter.default.publisher(for: .faemyrFocusSearch)) { _ in focusArmed = true; searchFocused = true }
    }

    func updateExpanded() {
        if searchFocused && !focusArmed && !hovering { searchFocused = false; NSApp.keyWindow?.makeFirstResponder(nil); return }
        if searchFocused { focusArmed = true } else if !hovering { focusArmed = false }
        let target = hovering || searchFocused || model.searchPanelOpen
        if target { withAnimation(.easeOut(duration: 0.21)) { expanded = true } }
        else { DispatchQueue.main.asyncAfter(deadline: .now() + 0.24) { if !hovering && !searchFocused && !model.searchPanelOpen { withAnimation(.easeOut(duration: 0.21)) { expanded = false } } } }
    }
    func togglePanel() { model.ui.showRightPanel.toggle(); model.saveInterface() }
}

struct CaptionButtonStyle: ButtonStyle {
    @Environment(\.theme) var theme
    @Environment(\.isEnabled) var enabled
    func makeBody(configuration: Configuration) -> some View {
        HoverWrap { h in
            configuration.label.frame(width: 46, height: 44)
                .background(configuration.isPressed ? theme.selected : h && enabled ? theme.hover : Color.clear)
                .opacity(enabled ? 1 : 0.45)
                .contentShape(Rectangle())
        }
    }
}

/// macOS toolbar-style icon button: soft rounded hover/press highlight instead of the Windows caption tile.
struct ToolbarIconStyle: ButtonStyle {
    @Environment(\.theme) var theme
    @Environment(\.isEnabled) var enabled
    func makeBody(configuration: Configuration) -> some View {
        HoverWrap { h in
            configuration.label.frame(width: 32, height: 28)
                .background(RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(configuration.isPressed ? theme.selected : h && enabled ? theme.hover : Color.clear))
                .opacity(enabled ? 1 : 0.45)
                .contentShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
                .animation(.easeOut(duration: 0.12), value: h)
        }
    }
}

extension Notification.Name {
    static let faemyrFocusSearch = Notification.Name("faemyr.focusSearch")
    static let faemyrCyclePane = Notification.Name("faemyr.cyclePane")
}

/// Keyboard focus helpers for the Mac keys (main.swift).
@MainActor enum KeyFocus {
    static var playPause: (() -> Void)?
    /// A text field or text view is being edited, or keyboard navigation is on (then Space presses the
    /// focused control, as everywhere on the Mac, and play/pause stays on the menu and the media keys).
    nonisolated static func typing(in window: NSWindow?) -> Bool {
        MainActor.assumeIsolated {
            if NSApp.isFullKeyboardAccessEnabled { return true }
            guard let r = (window ?? NSApp.keyWindow)?.firstResponder else { return false }
            if let t = r as? NSTextView { return t.isEditable || t.isFieldEditor }
            return r is NSTextField
        }
    }
}

/// The window's panes, in ⌃F6 order (the Mac counterpart of F6 on Windows).
enum Pane: Int, CaseIterable, Hashable { case sidebar, main, detail, player }

extension View {
    /// One pane: a focus section for Tab and arrow keys, a stop for ⌃F6 (with keyboard navigation on), and
    /// a visible ring while the pane itself holds focus.
    func pane(_ p: Pane, _ focus: FocusState<Pane?>.Binding, label: String, theme: Theme) -> some View {
        self.focusSection()
            .focusable(interactions: .activate)
            .focused(focus, equals: p)
            .focusEffectDisabled()
            .overlay {
                if focus.wrappedValue == p {
                    RoundedRectangle(cornerRadius: theme.panelRadius + 2, style: .continuous)
                        .strokeBorder(Color(nsColor: .keyboardFocusIndicatorColor), lineWidth: 3).padding(2).allowsHitTesting(false)
                }
            }
            .accessibilityElement(children: .contain).accessibilityLabel(label)
    }
}

// MARK: - Sidebar

struct Sidebar: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    var activeKey: String {
        // The settings window is modeless: keep highlighting the page that is open behind it (0.10.54).
        switch model.view { case "artists", "artist": return "artists"; case "tracks": return "tracks"; case "favorites": return "favorites"; case "playlists", "playlist": return "playlists"; case "queue": return "queue"; case "stats": return "stats"; case "browse": return "browse"; default: return "albums" }
    }
    var settingsButton: some View {
        NavButton(icon: "settings", title: tr("Ayarlar"), active: activeKey == "settings") { model.showSettings = true }
    }
    var rail: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(tr("KOLEKSİYON")).font(theme.font(10)).foregroundStyle(theme.muted).padding(.bottom, 16)
            ForEach([("albums", "album", "Albümler"), ("artists", "artist", "Sanatçılar"), ("tracks", "music", "Tüm parçalar"), ("favorites", "heart", "Favoriler"), ("playlists", "playlist", "Çalma listeleri"), ("queue", "queue", "Çalma kuyruğu"), ("browse", "browse", "Göz at"), ("stats", "stats", "İstatistikler")], id: \.0) { key, icon, title in
                if !theme.ui.hiddenNavigation.contains(key) {
                    NavButton(icon: icon, title: tr(title), active: activeKey == key) { model.navigate(key) }
                        .padding(.bottom, theme.ui.navigationGap)
                }
            }
        }
    }
    var body: some View {
        let side = ((theme.ui.sidebarWidth - 156) / 2).clamped(12, 22)
        // The whole rail when it fits; on a short window it scrolls above Settings.
        ViewThatFits(in: .vertical) {
            VStack(alignment: .leading, spacing: 0) {
                rail
                Spacer(minLength: 0)
                settingsButton
            }
            VStack(alignment: .leading, spacing: 0) {
                ScrollView { rail }.scrollIndicators(.automatic)
                Spacer(minLength: 0)
                settingsButton
            }
        }
        .padding(EdgeInsets(top: 22, leading: max(4, side - 8), bottom: 14, trailing: max(4, side - 8)))
        .accentPanel(theme.c("ModuleSidebarSurface"), rim: theme.c("SidebarFrameAccent"), radius: theme.panelRadius)
        .padding(8)
    }
}

struct NavButton: View {
    @Environment(\.theme) var theme
    let icon: String, title: String, active: Bool
    let action: () -> Void
    var body: some View {
        let fg = active ? theme.onAccent : theme.ink
        Button(action: action) {
            HStack(spacing: 10) { Icon(name: icon, size: 18, color: fg); Text(title).font(theme.font(14)).foregroundStyle(fg).lineLimit(1); Spacer(minLength: 0) }
                .padding(.horizontal, 12).frame(height: theme.ui.navigationHeight)
        }
        .buttonStyle(FButtonStyle(background: active ? theme.accent : theme.c("NavigationSurface"), foreground: fg, padding: EdgeInsets()))
    }
}

// MARK: - Backdrop (PageBackdrop.cs): blurred album art + tint gradient.

struct PageBackdrop: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var image: NSImage?
    @Local private var tint: RGBA = RGBA(35, 35, 35)
    var source: String? {
        guard model.ui.albumArtworkBackground else { return nil }
        if model.view == "album" { return model.library.first { $0.albumKey == model.albumKey && $0.cover.fileExists }?.cover }
        if model.view == "albums" || model.view == "artists" { return model.coverPath(model.now) }
        return nil
    }
    var body: some View {
        let src = source
        ZStack {
            if src != nil {
                LinearGradient(stops: gradientStops, startPoint: .topLeading, endPoint: .bottomTrailing)
                if let image {
                    GeometryReader { g in
                        Image(nsImage: image).resizable().interpolation(.high).aspectRatio(contentMode: .fill)
                            .frame(width: g.size.width, height: g.size.height)
                            .opacity(theme.ui.artworkOpacity / 100)
                            .clipped()
                    }
                }
            }
        }
        .ignoresSafeArea()
        .allowsHitTesting(false)
        .animation(.easeInOut(duration: 0.46), value: src)
        .task(id: (src ?? "") + model.themeId) {
            guard let src else { image = nil; return }
            let img = await ImageCache.shared.load(src, 256)
            let blur = theme.ui.artworkBlur
            image = await Task.detached { img.flatMap { Self.blurred($0, radius: blur) } }.value
            var t = RGBA(35, 35, 35)
            if let (r, g, b) = img?.averageRGB { t = RGBA(UInt8((r * 0.6).clamped(20, 115)), UInt8((g * 0.6).clamped(20, 115)), UInt8((b * 0.6).clamped(20, 135))) }
            tint = t
        }
    }
    /// BlurEffect Radius=90 over the window ≈ radius/6 px on the 256 px source.
    nonisolated static func blurred(_ image: NSImage, radius: Double) -> NSImage? {
        guard radius > 0 else { return image }
        guard let cg = image.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return image }
        let input = CIImage(cgImage: cg)
        let filter = CIFilter(name: "CIGaussianBlur", parameters: [kCIInputImageKey: input.clampedToExtent(), kCIInputRadiusKey: radius / 6])
        guard let out = filter?.outputImage?.cropped(to: input.extent), let result = CIContext().createCGImage(out, from: input.extent) else { return image }
        return NSImage(cgImage: result, size: image.size)
    }

    var gradientStops: [Gradient.Stop] {
        let light = model.themeId == "light"
        var t = tint
        if light { t = RGBA(UInt8(185 + Double(t.r) * 0.35), UInt8(185 + Double(t.g) * 0.35), UInt8(185 + Double(t.b) * 0.35)) }
        if let custom = model.appearance.colors["AlbumTint"], let c = RGBA(hex: custom) { t = c }
        let middle = light ? RGBA(UInt8(210 + Double(t.r) * 0.15), UInt8(210 + Double(t.g) * 0.15), UInt8(210 + Double(t.b) * 0.15)) : RGBA(UInt8(Double(t.r) * 0.55), UInt8(Double(t.g) * 0.55), UInt8(Double(t.b) * 0.65))
        return [.init(color: Color(t), location: 0), .init(color: Color(middle), location: 0.55), .init(color: theme.canvas, location: 1)]
    }
}

// MARK: - Window plumbing

/// Positions the traffic lights in the 44 pt title bar and keeps the window chrome transparent.
struct WindowConfigurator: NSViewRepresentable {
    /// Theme canvas behind the SwiftUI content, so the first frames and exposed areas are never
    /// white (0.10.54: "Remove white flashes at startup").
    var background: NSColor = .black
    func makeNSView(context: Context) -> NSView { let v = ConfigView(); v.background = background; return v }
    func updateNSView(_ nsView: NSView, context: Context) {
        guard let v = nsView as? ConfigView else { return }
        v.background = background; v.window?.backgroundColor = background
    }
    final class ConfigView: NSView {
        var observers: [NSObjectProtocol] = []
        var background: NSColor = .black
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            guard let w = window else { return }
            w.backgroundColor = background
            w.titlebarAppearsTransparent = true; w.titleVisibility = .hidden
            w.styleMask.insert(.fullSizeContentView)
            w.isMovableByWindowBackground = false
            // Check runs never touch the saved window frame in the real preferences.
            if !Snapshot.running { w.setFrameAutosaveName("FaemyrMain") }
            MainActor.assumeIsolated { FullscreenWindowState.watch(w) }
            layoutButtons()
            for n in [NSWindow.didResizeNotification, NSWindow.didEndLiveResizeNotification, NSWindow.didExitFullScreenNotification, NSWindow.didBecomeKeyNotification] {
                observers.append(NotificationCenter.default.addObserver(forName: n, object: w, queue: .main) { [weak self] _ in self?.layoutButtons() })
            }
        }
        func layoutButtons() {
            guard let w = window, !w.styleMask.contains(.fullScreen) else { return }
            for (i, type) in [NSWindow.ButtonType.closeButton, .miniaturizeButton, .zoomButton].enumerated() {
                guard let b = w.standardWindowButton(type), let sup = b.superview else { continue }
                let y = sup.frame.height - 22 - b.frame.height / 2
                b.setFrameOrigin(NSPoint(x: 16 + CGFloat(i) * 20, y: y))
            }
        }
    }
}

/// Lets the empty parts of the custom title bar move and zoom the window.
struct WindowDragArea: NSViewRepresentable {
    func makeNSView(context: Context) -> NSView { DragView() }
    func updateNSView(_ nsView: NSView, context: Context) {}
    final class DragView: NSView {
        override func mouseDown(with event: NSEvent) {
            if event.clickCount == 2 { window?.performZoom(nil) } else { window?.performDrag(with: event) }
        }
    }
}

// MARK: - Search results panel (SearchResults.cs)

/// Results open in an enlarged panel attached below the search box, grouped into artists, albums,
/// playlists and tracks. The page behind it is never filtered.
struct SearchPanel: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var monitor: Any?
    var body: some View {
        GeometryReader { window in
            let width = (window.size.width * 0.42).clamped(400, 640)
            let maxHeight = ((window.size.height + 46) * 0.72).clamped(260, 680)
            ScrollViewReader { proxy in
                ScrollView {
                    VStack(alignment: .leading, spacing: 0) {
                        if !model.searchNote.isEmpty && model.searchSections.isEmpty {
                            Text(model.searchNote).font(theme.font(14)).foregroundStyle(model.searchNoteIsError ? theme.accent : theme.muted)
                                .fixedSize(horizontal: false, vertical: true).padding(EdgeInsets(top: 10, leading: 8, bottom: 10, trailing: 8))
                        }
                        let flat = model.searchSections.flatMap(\.rows)
                        ForEach(Array(model.searchSections.enumerated()), id: \.element.id) { si, section in
                            Text(section.title).font(theme.font(12, .semibold)).foregroundStyle(theme.muted)
                                .padding(EdgeInsets(top: si == 0 ? 4 : 14, leading: 8, bottom: 6, trailing: 8))
                            ForEach(section.rows) { row in
                                let index = flat.firstIndex { $0.id == row.id } ?? -1
                                SearchResultRow(row: row, highlighted: index == model.searchHighlight).id(row.id)
                            }
                            if section.id == "tracks" {
                                if model.searchMoreCount > 0 {
                                    Button { model.showAllSearchTracks() } label: {
                                        Text(tr("Tüm parçaları göster") + " · " + numberText(model.searchMoreCount)).foregroundStyle(theme.accent)
                                            .padding(EdgeInsets(top: 8, leading: 12, bottom: 8, trailing: 8)).frame(maxWidth: .infinity, alignment: .leading).contentShape(Rectangle())
                                    }.buttonStyle(.plain)
                                } else if model.searchTrackOverflow {
                                    Text(tr("Daha fazla sonuç için aramayı daralt.")).font(theme.font(14)).foregroundStyle(theme.muted).padding(EdgeInsets(top: 10, leading: 8, bottom: 10, trailing: 8))
                                }
                            }
                        }
                    }
                    .padding(8)
                }
                .scrollIndicators(.automatic)
                .frame(width: width).frame(maxHeight: maxHeight).fixedSize(horizontal: false, vertical: true)
                .onChange(of: model.searchHighlight) {
                    let flat = model.searchSections.flatMap(\.rows)
                    if flat.indices.contains(model.searchHighlight) { proxy.scrollTo(flat[model.searchHighlight].id) }
                }
            }
            .background(RoundedRectangle(cornerRadius: theme.panelRadius, style: .continuous).fill(theme.surface))
            .overlay(RoundedRectangle(cornerRadius: theme.panelRadius, style: .continuous).strokeBorder(theme.line, lineWidth: 1))
            .clipShape(RoundedRectangle(cornerRadius: theme.panelRadius, style: .continuous))
            .shadow(color: .black.opacity(0.32), radius: 13, y: 8)
            .background(GeometryReader { g in Color.clear.onAppear { model.searchPanelFrame = g.frame(in: .global) }.onChange(of: g.frame(in: .global)) { model.searchPanelFrame = g.frame(in: .global) } })
        }
        .onAppear {
            // Clicks on the page (outside the panel and the search box) close it, and still reach the page.
            monitor = NSEvent.addLocalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown]) { e in
                if let w = e.window, let content = w.contentView {
                    let p = CGPoint(x: e.locationInWindow.x, y: content.bounds.height - e.locationInWindow.y)
                    if !model.searchPanelFrame.contains(p) && !model.searchBoxFrame.contains(p) { model.closeSearchResults() }
                }
                return e
            }
        }
        .onDisappear { if let m = monitor { NSEvent.removeMonitor(m) }; monitor = nil; model.searchHighlight = -1 }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didResignKeyNotification)) { _ in model.closeSearchResults() }
    }
}

struct SearchResultRow: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    let row: AppModel.SearchRow
    let highlighted: Bool
    @Local private var hover = false
    var body: some View {
        Button { model.openSearchRow(row) } label: {
            HStack(spacing: 0) {
                ZStack {
                    RoundedRectangle(cornerRadius: row.round ? 20 : theme.cardRadius * 0.4).fill(theme.control)
                    Text("♫").foregroundStyle(.gray)
                    Thumb(path: row.cover, pixels: 120, radius: row.round ? 20 : theme.cardRadius * 0.4)
                }
                .frame(width: 40, height: 40).clipShape(row.round ? AnyShape(Circle()) : AnyShape(RoundedRectangle(cornerRadius: theme.cardRadius * 0.4)))
                .padding(.trailing, 12)
                VStack(alignment: .leading, spacing: 2) {
                    Text(row.title).font(theme.font(15, .semibold)).lineLimit(1).truncationMode(.tail)
                    Text(row.detail).font(theme.font(12)).foregroundStyle(theme.muted).lineLimit(1).truncationMode(.tail)
                }
                Spacer(minLength: 0)
                if let t = row.trailing { Text(t).font(theme.font(12)).foregroundStyle(theme.muted).padding(.leading, 12).padding(.trailing, 4) }
            }
            .padding(EdgeInsets(top: 6, leading: 8, bottom: 6, trailing: 8))
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(RoundedRectangle(cornerRadius: theme.buttonRadius).fill(highlighted ? theme.selected : hover ? theme.hover : Color.clear))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .padding(.vertical, 1)
        .onHover { hover = $0 }
        .help(row.title + "\n" + row.detail)
    }
}

/// Top-bar badge shown only while a newer final release is available (TopBar.cs, Windows 1.0.0): a short
/// "Update available" accent pill with a download glyph; the version is in the tooltip and the VoiceOver name.
/// Clicking it opens Settings → Maintenance.
struct UpdateBadge: View {
    let version: String
    /// "İndiriliyor · 42 %", "Hazırlanıyor…", "Kuruluyor…" while an update runs; the badge is disabled then.
    var progress: String? = nil
    /// The click installs in place (true) or opens the download page (false).
    var install = true
    let open: () -> Void
    @Environment(\.theme) private var theme
    @Local private var hovering = false
    static var label: String { tr("Güncelleme mevcut") }
    static func tooltip(_ v: String, install: Bool = true) -> String {
        install ? trn("Faemyr {0} hazır · güncellemek için tıkla", v) : trn("Faemyr {0} hazır · indirme sayfasını açmak için tıkla", v)
    }
    static func accessibilityName(_ v: String) -> String { trn("Güncelleme mevcut: Faemyr {0}", v) }

    var body: some View {
        Button(action: open) {
            HStack(spacing: 6) {
                Image(systemName: progress == nil ? "arrow.down.to.line" : "arrow.triangle.2.circlepath").font(.system(size: 11.5, weight: .semibold))
                Text(progress ?? Self.label).font(theme.font(12.5, .semibold).monospacedDigit()).lineLimit(1).fixedSize()
            }
            .foregroundStyle(theme.onAccent)
            .padding(EdgeInsets(top: 4, leading: 12, bottom: 4, trailing: 14))
            .frame(minHeight: 26)
            .background(RoundedRectangle(cornerRadius: 13, style: .continuous).fill(theme.accent))
            .opacity(hovering ? 0.88 : 1)
            .contentShape(RoundedRectangle(cornerRadius: 13, style: .continuous))
        }
        .buttonStyle(.plain)
        .disabled(progress != nil)
        .onHover { hovering = $0 }
        .help(progress ?? Self.tooltip(version, install: install))
        .accessibilityLabel(Self.accessibilityName(version))
        .accessibilityValue(progress ?? "")
    }
}
