import SwiftUI
import AppKit
import Observation
import FaemyrCore

/// panel-settings.json (PanelCustomization.cs).
struct PanelPreferences: Codable, Equatable {
    var width: Double = 364
    var showCover = true, showTitle = true, showArtist = true, showLyrics = true, showTechnicalButton = true, showAudioOutput = true
    var hiddenFields: [String] = []
    enum CodingKeys: String, CodingKey { case width = "Width", showCover = "ShowCover", showTitle = "ShowTitle", showArtist = "ShowArtist", showLyrics = "ShowLyrics", showTechnicalButton = "ShowTechnicalButton", showAudioOutput = "ShowAudioOutput", hiddenFields = "HiddenFields" }
    init() {}
    init(from d: Decoder) throws {
        let c = try d.container(keyedBy: CodingKeys.self)
        width = ((try? c.decode(Double.self, forKey: .width)) ?? 364).clamped(280, 640)
        showCover = (try? c.decode(Bool.self, forKey: .showCover)) ?? true; showTitle = (try? c.decode(Bool.self, forKey: .showTitle)) ?? true
        showArtist = (try? c.decode(Bool.self, forKey: .showArtist)) ?? true; showLyrics = (try? c.decode(Bool.self, forKey: .showLyrics)) ?? true
        showTechnicalButton = (try? c.decode(Bool.self, forKey: .showTechnicalButton)) ?? true; showAudioOutput = (try? c.decode(Bool.self, forKey: .showAudioOutput)) ?? true
        hiddenFields = (try? c.decode([String].self, forKey: .hiddenFields)) ?? []
    }
    func isVisible(_ key: String) -> Bool { !hiddenFields.contains { $0.caseInsensitiveCompare(key) == .orderedSame } }
    static var path: String { Paths.file("panel-settings.json") }
    static func load() -> PanelPreferences { PlayerJson.read(PanelPreferences.self, path) ?? PanelPreferences() }
    func save() { try? PlayerJson.write(Self.path, self, pretty: true) }
}

/// signal-display.json (SignalPresentation.cs).
struct SignalDisplayPreferences: Codable, Equatable {
    var showHeading = true
    var hidden: [String] = ["gain", "decoder", "volume", "wavpack", "notes"]
    enum CodingKeys: String, CodingKey { case showHeading = "ShowHeading", hidden = "Hidden" }
    static let choices: [(String, String)] = [("source", "Kaynak ses biçimi"), ("device", "Çıkış aygıtı"), ("output", "Çıkış modu ve Windows biçimi"), ("gain", "ReplayGain"), ("decoder", "Decoder ve kesintisiz oynatma"), ("volume", "Ses seviyesi"), ("wavpack", "WavPack bilgisi"), ("notes", "Ek teknik notlar")]
    func shows(_ k: String) -> Bool { !hidden.contains(k) }
    static var path: String { Paths.file("signal-display.json") }
    func format(_ raw: String) -> String {
        let lines = raw.components(separatedBy: "\n")
        guard lines.contains(where: { $0.hasPrefix("Kaynak:") || $0.hasPrefix("DSD:") || $0.hasPrefix("Core Audio") }) else { return L.signal(raw) }
        var visible: [String] = []
        for line in lines {
            if line.hasPrefix("Kaynak:") || line.hasPrefix("DSD:") {
                if let arrow = line.firstIndex(of: "→") {
                    let src = shows("source"), dev = shows("device")
                    if src && dev { visible.append(line) } else if src { visible.append(String(line[..<arrow]).trimmingCharacters(in: .whitespaces)) }
                    else if dev { visible.append("Çıkış: " + line[line.index(after: arrow)...].trimmingCharacters(in: .whitespaces)) }
                } else if shows("source") { visible.append(line) }
                continue
            }
            let cat = line.hasPrefix("Core Audio") ? "output" : line.hasPrefix("ReplayGain") ? "gain" : line.hasPrefix("Akış decoder") ? "decoder" : line.hasPrefix("Ses %") || line.hasPrefix("Sessiz ·") ? "volume" : line.hasPrefix("WavPack:") ? "wavpack" : "notes"
            if shows(cat) { visible.append(line) }
        }
        return visible.isEmpty ? tr("Bilgileri seçmek için sağ tıkla.") : L.signal(visible.joined(separator: "\n"))
    }
}

struct NavigationPlace: Equatable {
    var view: String, album: String, artist: String, playlist: String, tab: String, query: String
    var key: String { view + "\n" + (view == "album" ? album : view == "artist" ? artist : view == "playlist" ? playlist : view == "favorites" ? tab : "") }
}

@MainActor @Observable
final class AppModel {
    // Library
    var library: [Track] = []
    var libraryReady = false
    var roots: [String] = []
    @ObservationIgnored var store: LibraryStore?
    @ObservationIgnored var favorites = FavoriteStore(directory: Paths.data)
    @ObservationIgnored var listening = ListeningStore(directory: Paths.data)
    @ObservationIgnored var tagOverrides = TagOverrideStore()
    @ObservationIgnored var tagHistory = TagHistory()
    var tagWorkBusy = false
    // Scrobbling (ListenBrainz)
    @ObservationIgnored let scrobbler = ScrobbleCenter()
    @ObservationIgnored var scrobbleSession: ScrobbleSession?
    @ObservationIgnored var scrobbleConnected = false
    var scrobbleRevision = 0
    // Maintenance (MaintenanceSettings.cs)
    var update: UpdateInfo?
    var updatePrefs = UpdatePreferences.load()
    var maintenanceRevision = 0
    @ObservationIgnored var maintenanceStarted = false
    var playlists: [LocalPlaylist] = []
    @ObservationIgnored var playlistStore: PlaylistStore?

    // Queue & playback
    var queue: [Track] = []
    var queueIndex = -1
    var now: Track?
    @ObservationIgnored let order = PlaybackOrder()
    var shuffle = false
    var repeatMode: RepeatMode = .off
    @ObservationIgnored let audio = AudioEngine()
    var isPlaying = false
    var isPaused = false
    var position: Double = 0
    var duration: Double = 0
    var resumePrepared = false
    var resumeSeconds: Double = 0
    var signalRaw = ""
    var nextTrack: Track?
    var queueUndo: [([Track], Int)] = []

    // Navigation
    var view = "albums"
    var albumKey = ""
    var artistName = ""
    var playlistId = ""
    var favoritesTab = "tracks"
    var search = ""
    var smartViewIndex = 0
    var ratingFilterIndex = 0
    var navigationHistory: [NavigationPlace] = []
    @ObservationIgnored var navigationPlace: NavigationPlace?
    var selectedPaths: Set<String> = []
    var scrollTarget: String?

    // Computed page content (RefreshView)
    var albumRows: [GalleryRow<AlbumCard>] = []
    var artistRows: [GalleryRow<ArtistCard>] = []
    var playlistCards: [LocalPlaylist] = []
    var trackRows: [Track] = []
    var discGrouped = false
    var pageTitle = ""
    var sectionTitle = ""
    var libraryStats = ""
    var emptyTitle = ""
    var emptyHint = ""
    var showCollectionEmpty = false
    var showEmptyPlaylistCreate = false
    var smartFilterError = ""
    var revision = 0

    // Preferences
    var themeId = Themes.loadThemeId()
    var appearance = AppearancePreferences.load()
    var ui = InterfacePreferences.load()
    var panel = PanelPreferences.load()
    var audioPrefs = AudioPreferences.load()
    var playerPrefs = PlayerPreferences.load()
    var lyricsPrefs = LyricsPreferences.load()
    var albumSort = AlbumSortSettings.load()
    var visualizerMode: VisualizerMode = .oscilloscope
    var signalDisplay = PlayerJson.read(SignalDisplayPreferences.self, SignalDisplayPreferences.path) ?? SignalDisplayPreferences()
    var photoPrefs = ArtistPhotoPreferences.load()
    var palette: Palette
    var theme: Theme { Theme(palette: palette, ui: ui) }

    // Status
    var status = ""
    var scanning = false
    @ObservationIgnored var scanTask: Task<Void, Never>?

    // Lyrics
    var lyricsDocument: LyricsDocument?
    var lyricLines: [LyricLine] = []
    var lyricActive = -1
    var lyricsStatus = ""
    var lyricsBusy = false
    @ObservationIgnored var lyricsTask: Task<Void, Never>?
    @ObservationIgnored let lyricsService = LyricsService()

    // Waveforms & bitrate
    var waveforms: [String: WaveformData] = [:]
    var waveformStatus: [String: String] = [:]
    @ObservationIgnored var waveformQueue: WaveformQueue!

    // Windows
    var fullscreen = false
    var fullscreenLyrics = true
    var showMiniPlayer = false
    var showSettings = false
    var settingsSection = "colors"
    var devices: [AudioDevice] = []

    // Artist profile
    var artistBiography: ArtistBiography?
    var artistBiographyText = ""
    var equalizerPrefs = EqualizerPreferences()
    var playbackPrefs = PlaybackPreferences()
    @ObservationIgnored var crossfadeAttempt: String?
    /// Applies a profile to the running output and refreshes the signal path.
    func applyEqualizerLive(_ profile: EqualizerProfile) {
        audio.applyEqualizer(profile)
        if now != nil && (audio.isPlaying || audio.isPaused) { signalRaw = audio.signal }
    }
    @ObservationIgnored var biographyTask: Task<Void, Never>?
    var artistPhotoPath: String?
    var artistPhotoCredit: ArtistPhoto?

    @ObservationIgnored var timer: Timer?
    @ObservationIgnored let tracker = ListeningTracker()
    @ObservationIgnored let playLog = PlayLog(directory: Paths.data)
    @ObservationIgnored var lastHistorySave = Date()
    @ObservationIgnored var searchWork: DispatchWorkItem?
    @ObservationIgnored var watcher: FolderWatcher?

    init() {
        L.load()
        palette = Themes.resolve(theme: Themes.loadThemeId(), appearance: AppearancePreferences.load())
        visualizerMode = ui.visualizerMode.flatMap(VisualizerMode.init(rawValue:)) ?? VisualizerPreferences.load().mode
        if let w = ui.rightPanelWidth { panel.width = w }
        waveformQueue = WaveformQueue { [weak self] t, data, error in
            guard let self else { return }
            if let data { self.waveforms[t.path] = data } else { self.waveformStatus[t.path] = error }
        }
        audio.volume = Float(playerPrefs.volume); audio.muted = playerPrefs.muted
        equalizerPrefs = EqualizerPreferences.load(); audio.applyEqualizer(equalizerPrefs.profile)
        playbackPrefs = PlaybackPreferences.load(); audio.setCrossfade(seconds: playbackPrefs.crossfadeSeconds)
        audio.onEnded = { [weak self] in Task { @MainActor in await self?.advance(natural: true) } }
        audio.onAdvanced = { [weak self] t in Task { @MainActor in self?.gaplessAdvanced(t) } }
        audio.onFailed = { [weak self] message in
            ErrorLog.note("Playback", message)
            Task { @MainActor in self?.status = message; self?.signalRaw = message; self?.resumePrepared = self?.now != nil }
        }
        do { playlistStore = try PlaylistStore(directory: Paths.data); playlists = playlistStore?.items ?? [] }
        catch { ErrorLog.write("Playlists", error); status = tr("Çalma listeleri okunamadı. Mevcut dosya korundu: ") + error.localizedDescription }
        devices = AudioDevices.outputs()
        AudioDevices.observe { [weak self] in Task { @MainActor in self?.devices = AudioDevices.outputs() } }
        libraryStats = tr("Arşivin hazırlanıyor…")
        timer = Timer.scheduledTimer(withTimeInterval: 0.1, repeats: true) { [weak self] _ in Task { @MainActor in self?.tick() } }
        Task { await loadLibrary() }
    }

    // MARK: Appearance

    func applyAppearance() {
        palette = Themes.resolve(theme: themeId, appearance: appearance)
    }
    func saveInterface() { ui.save() }

    // MARK: Startup

    func loadLibrary() async {
        do {
            let s = try LibraryStore()
            store = s
            let loaded = await Task.detached { s.load() }.value
            roots = s.roots()
            var overridden: [Track] = []
            for t in loaded { favorites.apply(t); if tagOverrides.has(t.path) { tagOverrides.apply(t); overridden.append(t) } }
            library = loaded
            if !overridden.isEmpty { s.saveMany(overridden) }
            let changed = AlbumGrouping.apply(library)
            if !changed.isEmpty { s.saveMany(changed); favorites.migrateAlbumEditions(library) }
        } catch { ErrorLog.write("Library", error); status = tr("Arşiv açılamadı: ") + error.localizedDescription }
        ErrorLog.musicRoots = roots
        libraryReady = true
        restoreSession()
        refresh()
        startWatching()
        if !roots.isEmpty { Task { await scan(roots, quiet: true) } }
        startScrobbling()
        startMaintenance()
        if playerPrefs.autoPlayOnStartup, let now { try? await play(now, start: resumeSeconds) }
    }

    func restoreSession() {
        guard let s = PlayerSession.load() else { return }
        let r = s.resolve(library)
        queue = r.queue; queueIndex = r.index; now = r.current
        if let o = s.order { order.restore(o) }
        shuffle = order.shuffle; repeatMode = order.repeat
        if let t = r.current { resumePrepared = true; resumeSeconds = r.seconds; position = r.seconds; duration = t.seconds; showDetails(t) }
        view = ["albums", "artists", "tracks", "favorites", "playlists", "queue", "stats", "browse", "album", "artist", "playlist"].contains(s.view) ? s.view : "albums"
        albumKey = s.albumKey; artistName = s.artistName; playlistId = s.playlistId; favoritesTab = s.favoritesTab; search = s.search
        smartViewIndex = s.smartViewIndex.clamped(0, smartPresets.count - 1)
        restoreRadio(s.radioSeed)
        if view == "album" && !library.contains(where: { $0.albumKey == albumKey }) { view = "albums" }
        if view == "artist" && ArtistCatalog.resolveProfile(library, artistName) == nil { view = "artists" }
        if view == "playlist" && currentPlaylist == nil { view = "playlists" }
        updateNextTrack()
    }

    func saveSession() {
        var s = PlayerSession()
        s.queue = queue.map(\.path); s.queueIndex = queueIndex; s.trackPath = now?.path
        s.seconds = isPlaying || isPaused ? audio.position : resumeSeconds
        s.view = view; s.albumKey = albumKey; s.artistName = artistName; s.playlistId = playlistId; s.search = search; s.favoritesTab = favoritesTab
        s.order = order.capture(); s.smartViewIndex = smartViewIndex
        s.radioSeed = radio?.origin.path
        s.save()
    }

    func shutdown() {
        finishListening()
        let center = scrobbler; Task { await center.stop() }
        saveSession(); saveListening(); playerPrefs.save(); panel.save()
        audio.shutdown()
        try? PlayerJson.write(Paths.file("queue.json"), queue.map(\.path))
        AudioEngine.trimCache()
    }

    // MARK: Timer (MainWindow timer.Tick)

    func tick() {
        guard libraryReady else { return }
        // @Observable notifies on every assignment, even an equal one; assigning unchanged values ten times a
        // second invalidated every view that reads them and kept the whole window re-laying out.
        func set<V: Equatable>(_ key: ReferenceWritableKeyPath<AppModel, V>, _ value: V) { if self[keyPath: key] != value { self[keyPath: key] = value } }
        set(\.isPlaying, audio.isPlaying); set(\.isPaused, audio.isPaused)
        if isPlaying || isPaused { set(\.position, audio.position); set(\.duration, audio.duration) }
        else if resumePrepared { set(\.position, resumeSeconds); set(\.duration, now?.seconds ?? 0) }
        updateListening()
        updateLyricsPlayback()
        updateSleepTimer()
        // Album crossfade (off by default): on an automatic change to another album's track, start the next track
        // `seconds` before the end; within an album the gapless preload below keeps playback bit-perfect.
        let fade = playbackPrefs.crossfadeSeconds
        if fade > 0, let t = now, isPlaying, !audio.crossfading, crossfadeAttempt != t.path, audio.duration - audio.position <= Double(fade) {
            crossfadeAttempt = t.path
            let i = order.peek(queue.count, queueIndex, true)
            if queue.indices.contains(i), AudioEngine.crossfadeApplies(t, queue[i], seconds: fade) {
                if audio.hasPreloaded { audio.cancelPreload() }
                if audio.crossfade(to: queue[i], seconds: fade) { gaplessAdvanced(queue[i]) }
            }
        }
        let nextIndex = order.peek(queue.count, queueIndex, true)
        let crossfadeNext = fade > 0 && now != nil && queue.indices.contains(nextIndex) && AudioEngine.crossfadeApplies(now!, queue[nextIndex], seconds: fade)
        if !crossfadeNext, let t = now, isPlaying, !audio.hasPreloaded, preloadAttempt != t.path, audio.duration - audio.position < 12 { preloadAttempt = t.path; preloadNext() }
    }
    @ObservationIgnored var preloadAttempt: String?

    // MARK: Navigation & RefreshView

    func navigate(_ v: String) { if v == "browse" { browseValue = ""; browseName = ""; browseShowTracks = false }; view = v; refresh() }
    func openAlbum(_ key: String) { albumKey = key; view = "album"; refresh() }
    func openPlaylist(_ id: String) { playlistId = id; view = "playlist"; search = ""; refresh() }
    func openArtist(_ name: String) {
        guard let profile = ArtistCatalog.resolveProfile(library, name.trimmingCharacters(in: .whitespaces)) else { return }
        if fullscreen { fullscreen = false }
        artistName = profile; view = "artist"; search = ""; refresh()
    }
    func openTrackAlbum(_ t: Track) {
        guard let current = library.first(where: { $0.path.caseInsensitiveCompare(t.path) == .orderedSame }) else { return }
        albumKey = current.albumKey; view = "album"; search = ""; refresh()
    }
    var currentPlaylist: LocalPlaylist? { playlists.first { $0.id == playlistId } }

    // MARK: Search panel (SearchResults.cs)

    struct SearchRow: Identifiable {
        enum Kind { case artist(String), album(String), playlist(String), track(Track) }
        let id = UUID()
        let cover: String?, round: Bool, title: String, detail: String, trailing: String?, kind: Kind
    }
    struct SearchSection: Identifiable { let id: String; let title: String; var rows: [SearchRow] }
    var searchSections: [SearchSection] = []
    var searchNote = ""
    var searchNoteIsError = false
    var searchPanelOpen = false
    var searchShowAllTracks = false
    var searchMoreCount = 0
    var searchTrackOverflow = false
    var searchFocused = false
    @ObservationIgnored var searchTrackMatches: [Track] = []
    @ObservationIgnored var searchResultsQuery = ""
    static let searchArtistLimit = 4, searchAlbumLimit = 6, searchPlaylistLimit = 3, searchTrackPreview = 8, searchTrackLimit = 200

    /// Called after the typing delay; opens the panel only while the search box has focus.
    func searchChanged() {
        searchWork?.cancel()
        let w = DispatchWorkItem { [weak self] in Task { @MainActor in self?.updateSearchResults() } }
        searchWork = w; DispatchQueue.main.asyncAfter(deadline: .now() + 0.18, execute: w)
    }
    func updateSearchResults() {
        guard libraryReady else { return }
        if search.trimmingCharacters(in: .whitespaces).isEmpty { closeSearchResults(); return }
        searchShowAllTracks = false; buildSearchResults()
        if searchFocused && !fullscreen { searchPanelOpen = true }
    }
    func showSearchResults() {
        let q = search.trimmingCharacters(in: .whitespaces)
        guard libraryReady, !fullscreen, !q.isEmpty else { return }
        if searchResultsQuery != q { buildSearchResults() }
        searchPanelOpen = true
    }
    func closeSearchResults() { searchPanelOpen = false; searchShowAllTracks = false; searchHighlight = -1 }

    private static func rank(_ text: String, _ folded: String) -> Int {
        let v = SearchText.fold(text); return v.hasPrefix(folded) ? 0 : v.range(of: folded, options: .literal) != nil ? 1 : 2
    }
    func buildSearchResults() {
        let query = search.trimmingCharacters(in: .whitespaces); searchResultsQuery = query
        searchSections = []; searchNote = ""; searchNoteIsError = false; searchMoreCount = 0; searchTrackOverflow = false
        var err = ""; let match = TrackQuery.compile(query, listening, &err)
        if !err.isEmpty { searchNote = err; searchNoteIsError = true; searchTrackMatches = []; return }
        let folded = SearchText.fold(query)
        // Same order as the All tracks page, with title matches first.
        let tracks = library.filter(match).sorted { a, b in
            let ra = Self.rank(a.title, folded) == 2 ? 1 : 0, rb = Self.rank(b.title, folded) == 2 ? 1 : 0
            if ra != rb { return ra < rb }
            if a.artist != b.artist { return a.artist.ciCompare(b.artist) == .orderedAscending }
            if a.album != b.album { return a.album.ciCompare(b.album) == .orderedAscending }
            if a.disc != b.disc { return a.disc < b.disc }
            return a.number < b.number
        }
        searchTrackMatches = tracks
        let names = Set(ArtistCatalog.cards(tracks).map { $0.name.lowercased() })
        let artists = ArtistCatalog.cards(library).filter { names.contains($0.name.lowercased()) }
            .sorted { (Self.rank($0.name, folded), -$0.tracks) < (Self.rank($1.name, folded), -$1.tracks) }.prefix(Self.searchArtistLimit)
        let albums = albumCards(tracks).sorted { a, b in
            let x = min(Self.rank(a.title, folded), Self.rank(a.artist, folded) + 1), y = min(Self.rank(b.title, folded), Self.rank(b.artist, folded) + 1)
            return x != y ? x < y : a.title.ciCompare(b.title) == .orderedAscending
        }.prefix(Self.searchAlbumLimit)
        let lists = playlists.filter { SearchText.contains($0.name + " " + $0.description, query) }
            .sorted { Self.rank($0.name, folded) < Self.rank($1.name, folded) }.prefix(Self.searchPlaylistLimit)
        if artists.isEmpty && albums.isEmpty && lists.isEmpty && tracks.isEmpty { searchNote = tr("Sonuç bulunamadı."); return }
        if !artists.isEmpty { searchSections.append(SearchSection(id: "artists", title: tr("Sanatçılar"), rows: artists.map {
            SearchRow(cover: $0.cover, round: true, title: $0.name, detail: $0.detail, trailing: nil, kind: .artist($0.name)) })) }
        if !albums.isEmpty { searchSections.append(SearchSection(id: "albums", title: tr("Albümler"), rows: albums.map {
            SearchRow(cover: $0.cover, round: false, title: $0.title, detail: $0.artist + ($0.year > 0 ? " · \($0.year)" : ""), trailing: nil, kind: .album($0.key)) })) }
        if !lists.isEmpty { searchSections.append(SearchSection(id: "playlists", title: tr("Çalma listeleri"), rows: lists.map { p in
            var p = p; if p.smartQuery != nil { p.smartCount = PlaylistStore.resolve(p, library, listening).count }
            return SearchRow(cover: p.cover.isEmpty ? nil : p.cover, round: false, title: p.name, detail: p.detail, trailing: nil, kind: .playlist(p.id)) })) }
        if !tracks.isEmpty { searchSections.append(SearchSection(id: "tracks", title: tr("Parçalar"), rows: searchTrackRows())) }
    }
    private func searchTrackRows() -> [SearchRow] {
        let shown = min(searchTrackMatches.count, searchShowAllTracks ? Self.searchTrackLimit : Self.searchTrackPreview)
        searchMoreCount = !searchShowAllTracks && searchTrackMatches.count > shown ? searchTrackMatches.count : 0
        searchTrackOverflow = searchShowAllTracks && searchTrackMatches.count > Self.searchTrackLimit
        return searchTrackMatches.prefix(shown).map { SearchRow(cover: coverPath($0), round: false, title: $0.title, detail: $0.artist + " · " + $0.album, trailing: $0.duration, kind: .track($0)) }
    }
    var searchHighlight = -1
    @ObservationIgnored var searchBoxFrame = CGRect.zero
    @ObservationIgnored var searchPanelFrame = CGRect.zero
    /// Down enters the results, Up returns to the box at the first row (SearchBox_PreviewKeyDown).
    func moveSearchHighlight(_ delta: Int) -> Bool {
        guard searchPanelOpen else { return false }
        let count = searchSections.reduce(0) { $0 + $1.rows.count }
        guard count > 0 else { return false }
        searchHighlight = max(-1, min(count - 1, searchHighlight + delta)); return true
    }
    /// Enter opens the highlighted row, or the first result.
    func openHighlightedSearchRow() {
        let rows = searchSections.flatMap(\.rows)
        guard !rows.isEmpty else { return }
        openSearchRow(rows[rows.indices.contains(searchHighlight) ? searchHighlight : 0])
    }
    func showAllSearchTracks() {
        searchShowAllTracks = true
        if let i = searchSections.firstIndex(where: { $0.id == "tracks" }) { searchSections[i].rows = searchTrackRows() }
    }
    func openSearchRow(_ row: SearchRow) {
        closeSearchResults()
        if fullscreen { fullscreen = false }
        switch row.kind {
        case .artist(let name): openArtist(name)
        case .album(let key): albumKey = key; view = "album"; refresh()
        case .playlist(let id): playlistId = id; view = "playlist"; refresh()
        case .track(let t):
            // Plays the chosen track with all matching tracks as the queue.
            stopRadio(); rememberQueue(); queue = searchTrackMatches; queueIndex = queue.firstIndex { $0 === t } ?? 0; order.reset(queue.count, queueIndex)
            Task { try? await play(t); if view == "queue" { refresh() } }
        }
    }

    func recordNavigation() {
        let next = NavigationPlace(view: view, album: albumKey, artist: artistName, playlist: playlistId, tab: favoritesTab, query: search)
        if let p = navigationPlace, p.key != next.key, !navigatingBack {
            navigationHistory.append(p); if navigationHistory.count > 100 { navigationHistory.removeFirst() }
        }
        navigationPlace = next
    }
    @ObservationIgnored var navigatingBack = false
    func navigateBack() {
        guard libraryReady, let prev = navigationHistory.popLast() else { return }
        navigatingBack = true; defer { navigatingBack = false }
        view = prev.view; albumKey = prev.album; artistName = prev.artist; playlistId = prev.playlist; favoritesTab = prev.tab; search = prev.query
        if view == "album" && !library.contains(where: { $0.albumKey == albumKey }) { view = "albums" }
        if view == "artist" && ArtistCatalog.resolveProfile(library, artistName) == nil { view = "artists" }
        if view == "playlist" && currentPlaylist == nil { view = "playlists" }
        refresh()
    }

    var isHero: Bool { view == "album" || view == "playlist" }
    var isCollection: Bool { ["albums", "artists", "artist", "playlists"].contains(view) || (view == "browse" && !browseShowsTracks) || (view == "favorites" && favoritesTab == "albums") }

    func albumCards(_ tracks: [Track]) -> [AlbumCard] {
        var groups: [String: [Track]] = [:]; var order: [String] = []
        for t in tracks { if groups[t.albumKey] == nil { order.append(t.albumKey) }; groups[t.albumKey, default: []].append(t) }
        return order.map { key in
            let g = groups[key]!, f = g[0]
            return AlbumCard(key: key, title: f.album + (f.editionLabel.isEmpty ? "" : " · " + f.editionLabel), artist: f.albumArtist,
                             cover: g.lazy.map(\.cover).first { $0.fileExists }, count: g.count, year: AlbumSorting.year(g), isFavorite: favorites.isAlbumFavorite(key))
        }
    }

    func refresh() {
        guard libraryReady else { return }
        recordNavigation()
        // The top search shows its results in its own panel and never filters pages (0.10.54).
        let query = ""
        var err = ""
        let match = TrackQuery.compile(query, listening, &err)
        let list = query.isEmpty ? library : library.filter(match)
        smartFilterError = err
        let favoriteAlbums = view == "favorites" && favoritesTab == "albums", favoriteTracks = view == "favorites" && !favoriteAlbums
        let gallery = view == "albums" || view == "artist" || favoriteAlbums
        let profile = view == "artist"
        let albumCount = Set(library.map(\.albumKey)).count
        let hours = library.reduce(0) { $0 + $1.seconds } / 3600
        libraryStats = numberText(library.count) + tr(" parça · ") + numberText(albumCount) + tr(" albüm · ") + trimmedNumber(hours, 1) + tr(" saat müzik")
        showCollectionEmpty = false; showEmptyPlaylistCreate = false
        trackRows = []

        if gallery {
            var source = list
            if profile { let keys = ArtistCatalog.albumKeys(library, artistName); source = list.filter { keys.contains($0.albumKey) } }
            if favoriteAlbums { source = source.filter { favorites.isAlbumFavorite($0.albumKey) } }
            let cards = AlbumSorting.sort(albumCards(source), albumSort.mode)
            var key: ((AlbumCard) -> String)?
            if view == "albums" && albumSort.groupByLetter { key = albumSort.mode == .artist ? { $0.artist } : albumSort.mode == .title ? { $0.title } : nil }
            albumRows = GallerySections.rows(cards, columns: ui.albumColumns, key: key)
            pageTitle = favoriteAlbums ? tr("Favoriler") : tr("Albümlerin")
            if favoriteAlbums && cards.isEmpty { showEmpty(query.isEmpty ? tr("Henüz favori albüm yok.") : tr("Albüm bulunamadı."), tr("Albüme sağ tıklayıp Favorile seçeneğini kullanarak veya albümü açıp kalp düğmesiyle buraya ekleyebilirsin.")) }
            sectionTitle = profile ? tr("Albümler") : query.isEmpty ? tr("Albümler") : tr("Arama sonuçları")
            if profile { loadArtistProfile() }
        } else if view == "artists" {
            pageTitle = tr("Sanatçılar"); sectionTitle = tr("Koleksiyonundaki sanatçılar")
            let artists = ArtistCatalog.cards(list), descending = albumSort.artistMode == .nameDescending
            artistRows = GallerySections.rows(descending ? artists.reversed() : artists, columns: ui.artistColumns, key: albumSort.groupByLetter ? { $0.name } : nil, descending: descending)
        } else if view == "browse" && !browseShowsTracks {
            browseEntries = browseTab == "year" ? LibraryBrowser.years(library) : browseTab == "composer" ? LibraryBrowser.composers(library)
                : browseTab == "folder" ? LibraryBrowser.folders(library, parent: browseValue, roots: roots) : LibraryBrowser.genres(library)
            pageTitle = browseValue.isEmpty ? tr("Göz at") : browseName; sectionTitle = ""
            if !browseValue.isEmpty { libraryStats = browseValue + " · " + trn("{0:N0} parça", library.filter { LibraryBrowser.inFolder($0, browseValue) }.count) }
            else {
                let known = browseEntries.filter { $0.key != LibraryBrowser.unknown }.count
                libraryStats = browseTab == "year" ? trn("{0:N0} yıl", browseEntries.count) : browseTab == "composer" ? trn("{0:N0} besteci", known) : browseTab == "folder" ? trn("{0:N0} klasör", browseEntries.count) : trn("{0:N0} tür", known)
            }
            if browseEntries.isEmpty { showEmpty(tr("Burada gösterilecek bir şey yok."), browseTab == "composer" ? tr("Parçalarında besteci etiketi yok. Etiket düzenleyiciden ekleyebilirsin.") : tr("Müzik arşivine klasör eklediğinde burada görünür.")) }
        } else if view == "stats" {
            refreshStatistics()
            pageTitle = tr("Dinleme istatistikleri"); sectionTitle = tr("Dinleme özeti")
            libraryStats = statsSummary.empty ? statsLabel(statsRange) : trn("{0} · {1} · {2:N0} dinleme", statsLabel(statsRange), Self.listeningTime(statsSummary.seconds), statsSummary.plays)
        } else if view == "playlists" {
            for p in playlists where p.smartQuery != nil { p.smartCount = PlaylistStore.resolve(p, library, listening).count }
            pageTitle = tr("Çalma listelerin"); sectionTitle = tr("Senin seçkin")
            playlistCards = playlists.filter { query.isEmpty || SearchText.contains($0.name + " " + $0.description, query) }.sorted { $0.name.ciCompare($1.name) == .orderedAscending }
            if playlistCards.isEmpty { showCollectionEmpty = true; showEmptyPlaylistCreate = true; emptyTitle = query.isEmpty ? tr("Kendi seçkini oluştur.") : tr("Liste bulunamadı."); emptyHint = tr("Sevdiğin parçaları bir araya getir, listene bir kapak seç.") }
        } else {
            let albumSongs = view == "album" ? library.filter { $0.albumKey == albumKey } : nil
            var result: [Track]
            if view == "queue" { result = queue }
            else if view == "browse" { result = browseSelection() }
            else if view == "playlist", let p = currentPlaylist { result = PlaylistStore.resolve(p, library, listening) }
            else if let albumSongs { result = AlbumDiscs.order(albumSongs) }
            else { result = library.sorted { a, b in
                if a.artist != b.artist { return a.artist < b.artist }; if a.album != b.album { return a.album < b.album }
                if a.disc != b.disc { return a.disc < b.disc }; return a.number < b.number } }
            if !query.isEmpty { result = result.filter(match) }
            if view == "tracks" {
                let preset = smartPresets[smartViewIndex.clamped(0, smartPresets.count - 1)]
                var e = ""; let m = TrackQuery.compile(preset.query, listening, &e)
                result = result.filter(m)
                if preset.sort != "library" || smartViewIndex > 0 { result = TrackQuery.sort(result, preset.sort, listening) }
                if let stars = ratingFilterChoices[ratingFilterIndex].stars { result = result.filter { $0.rating == stars } }
            }
            if favoriteTracks { result = result.filter { favorites.isTrackFavorite($0.path) } }
            trackRows = result
            discGrouped = albumSongs != nil && AlbumDiscs.multiple(albumSongs!)
            if isHero { for t in result { if ui.showWaveforms && waveforms[t.path] == nil { waveformQueue.enqueue(t, urgent: true) } } }
            pageTitle = view == "browse" ? browseName : favoriteTracks ? tr("Favoriler") : view == "queue" ? tr("Çalma kuyruğu") : view == "album" ? (albumSongs?.first?.album ?? tr("Albüm")) : view == "playlist" ? (currentPlaylist?.name ?? tr("Çalma listesi")) : tr("Tüm parçalar")
            sectionTitle = view == "queue" ? (radio != nil ? trn("Radyo · “{0}” ve benzerleri · {1} parça sırada", radio!.origin.title, queue.count) : "\(queue.count)" + tr(" parça sırada")) : ""
            if favoriteTracks && result.isEmpty { showEmpty(query.isEmpty ? tr("Henüz favori parça yok.") : tr("Parça bulunamadı."), tr("Bir parçanın yanındaki kalbe tıklayarak veya sağ tık menüsünden favorilerine ekleyebilirsin.")) }
            if view == "tracks" && result.isEmpty && !library.isEmpty { showEmpty(tr("Eşleşen parça yok."), tr("Aramanı veya yıldız filtresini değiştirebilirsin.")) }
            if view == "playlist" && result.isEmpty { showCollectionEmpty = true; emptyTitle = tr("Bu liste müziğini bekliyor."); emptyHint = tr("Albümlerde veya tüm parçalarda bir parçaya sağ tıkla; “Çalma listesine ekle” menüsünden bu listeyi seç.") }
        }
        if view == "favorites" {
            libraryStats = "\(library.filter { favorites.isTrackFavorite($0.path) }.count)" + tr(" favori parça · ") + "\(Set(library.filter { favorites.isAlbumFavorite($0.albumKey) }.map(\.albumKey)).count)" + tr(" favori albüm")
        }
        updateNextTrack()
        revision &+= 1
    }
    func showEmpty(_ title: String, _ hint: String) { showCollectionEmpty = true; showEmptyPlaylistCreate = false; emptyTitle = title; emptyHint = hint }

    // MARK: Favorites / ratings

    func toggleTrackFavorite(_ t: Track) {
        do { try favorites.setTrackFavorite(t.path, !favorites.isTrackFavorite(t.path)) } catch { alert(tr("Favori veya yıldız kaydedilemedi.") + "\n" + error.localizedDescription); return }
        sync(t.path); if view == "favorites" { refresh() } else { revision &+= 1 }
    }
    func rate(_ t: Track, _ r: Int) {
        do { try favorites.setRating(t.path, r) } catch { alert(tr("Favori veya yıldız kaydedilemedi.") + "\n" + error.localizedDescription); return }
        sync(t.path); if view == "tracks" && ratingFilterChoices[ratingFilterIndex].stars != nil { refresh() } else { revision &+= 1 }
    }
    func toggleAlbumFavorite(_ key: String) {
        do { try favorites.setAlbumFavorite(key, !favorites.isAlbumFavorite(key)) } catch { alert(error.localizedDescription); return }
        refresh()
    }
    func sync(_ path: String) {
        for t in library where t.path.caseInsensitiveCompare(path) == .orderedSame { favorites.apply(t) }
        for t in queue where t.path.caseInsensitiveCompare(path) == .orderedSame { favorites.apply(t) }
        if let now, now.path.caseInsensitiveCompare(path) == .orderedSame { favorites.apply(now) }
    }

    func alert(_ text: String, title: String = "Faemyr") {
        let a = NSAlert(); a.messageText = title; a.informativeText = text; a.addButton(withTitle: tr("Tamam")); a.runModal()
    }

    // MARK: Playback

    // MARK: Browse (BrowseView.cs)

    var browseTab = "genre"
    var browseValue = ""
    var browseName = ""
    var browseShowTracks = false
    var browseEntries: [BrowseEntry] = []
    var browseShowsTracks: Bool { view == "browse" && !browseValue.isEmpty && (browseTab != "folder" || browseShowTracks) }
    /// What the page Play plays on Browse: the selected value's tracks, or the whole library.
    func browseTracks() -> [Track] { browseValue.isEmpty ? library : browseSelection() }
    func browseSelection() -> [Track] {
        browseValue.isEmpty ? [] : LibraryBrowser.order(library.filter { LibraryBrowser.matches($0, kind: browseTab, key: browseValue) }, kind: browseTab)
    }
    func browseFolderHasChildren(_ folder: String) -> Bool {
        library.contains { LibraryBrowser.inFolder($0, folder) && ($0.audioPath as NSString).deletingLastPathComponent.caseInsensitiveCompare(folder) != .orderedSame }
    }
    func openBrowse() { view = "browse"; browseValue = ""; browseName = ""; browseShowTracks = false; refresh() }
    func setBrowseTab(_ tab: String) { browseTab = tab; browseValue = ""; browseName = ""; browseShowTracks = false; view = "browse"; refresh() }
    func openBrowseEntry(_ e: BrowseEntry) { browseValue = e.key; browseName = e.name; browseShowTracks = e.kind != "folder" || !e.hasChildren; refresh() }
    func browseBack() {
        if browseTab == "folder" && !browseValue.isEmpty {
            if browseShowTracks && browseFolderHasChildren(browseValue) { browseShowTracks = false; refresh(); return }
            let parent = (browseValue as NSString).deletingLastPathComponent
            let top = LibraryBrowser.topFolders(library, roots: roots).contains { $0.caseInsensitiveCompare(browseValue) == .orderedSame }
            browseValue = top || parent.isEmpty || parent == browseValue ? "" : parent
            browseName = browseValue.isEmpty ? "" : (browseValue as NSString).lastPathComponent; browseShowTracks = false
        } else { browseValue = ""; browseName = ""; browseShowTracks = false }
        refresh()
    }

    // MARK: M3U (M3uPlaylists.cs)

    func importM3u() {
        let panel = NSOpenPanel(); panel.title = tr("M3U çalma listesi seç"); panel.allowedContentTypes = []; panel.allowsOtherFileTypes = true
        panel.allowedFileTypes = ["m3u", "m3u8"]
        guard panel.runModal() == .OK, let url = panel.url else { return }
        let report: M3uReport
        do { report = try M3u.read(url.path, library: library) } catch { status = tr("Çalma listesi okunamadı: ") + error.localizedDescription; return }
        if !report.matched.isEmpty {
            let p = LocalPlaylist(); p.name = report.name.isEmpty ? tr("İçe aktarılan liste") : report.name
            p.description = trn("{0} dosyasından içe aktarıldı.", url.lastPathComponent); p.tracks = report.matched
            playlists.append(p); savePlaylists()
            playlistId = p.id; view = "playlist"; refresh()
        }
        var summary = report.matched.isEmpty ? tr("Listedeki parçaların hiçbiri arşivde bulunamadı; çalma listesi oluşturulmadı.") : trn("“{0}” listesi oluşturuldu: {1} parça eşleşti.", report.name, report.matched.count)
        if report.duplicates > 0 { summary += " " + trn("{0} tekrar eden satır bir kez eklendi.", report.duplicates) }
        if !report.unmatched.isEmpty {
            summary += " " + trn("{0} satır eşleşmedi.", report.unmatched.count) + "\n\n" + tr("Eşleşmeyen satırlar aşağıda; arşivde olmayan, taşınmış dosyalar veya internet adresleri olabilir.") + "\n\n" + report.unmatched.prefix(200).joined(separator: "\n")
        }
        alert(summary, title: tr("M3U içe aktarma raporu"))
    }
    func exportM3u(relative: Bool) {
        guard let p = currentPlaylist else { return }
        let panel = NSSavePanel(); panel.title = tr("Çalma listesini dışa aktar"); panel.nameFieldStringValue = p.name + ".m3u8"; panel.allowedFileTypes = ["m3u8", "m3u"]
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do { let r = try M3u.write(trackRows, to: url.path, relative: relative); status = url.lastPathComponent + " · " + trn("{0:N0} parça", r.written) }
        catch { status = error.localizedDescription }
    }

    // MARK: Local radio (StatisticsView.cs radio part)

    final class RadioSession { let origin: Track; var history: [Track] = []; var filling = false; init(_ o: Track) { origin = o } }
    @ObservationIgnored var radio: RadioSession? { didSet { radioOn = radio != nil } }
    @ObservationIgnored var radioPending: RadioSession?
    var radioOn = false
    static let radioAhead = 4, radioBatch = 8
    var radioTitle: String { radio?.origin.title ?? "" }

    func pickRadio(current: Track, origin: Track, recent: [Track], count: Int, excludeQueue: Bool) async -> [Track] {
        let snapshot = library, history = listening.all
        var exclude = Set(recent.map { $0.path.lowercased() })
        if excludeQueue { for t in queue { exclude.insert(t.path.lowercased()) } }
        let seed = UInt64.random(in: 1...UInt64.max), now = Date()
        return await Task.detached {
            var rng = SeededRandom(seed: seed)
            return LocalRadio.pick(library: snapshot, current: current, origin: origin, recent: recent, exclude: exclude, history: history, count: count, random: &rng, now: now)
        }.value
    }
    /// Builds the radio queue from `seed`; plays it unless the seed is the track already playing.
    func startRadio(_ seed: Track) async {
        guard libraryReady else { return }
        let origin = library.first { $0.path.caseInsensitiveCompare(seed.path) == .orderedSame } ?? seed
        let session = RadioSession(origin); radioPending = session
        status = trn("Radyo hazırlanıyor · “{0}”", origin.title)
        let picks = await pickRadio(current: origin, origin: origin, recent: [], count: Self.radioBatch, excludeQueue: false)
        guard radioPending === session else { return }
        radioPending = nil
        if picks.isEmpty { status = tr("Radyo için arşivde benzer parça bulunamadı."); return }
        session.history.append(origin); status = trn("Radyo · “{0}” ile benzer parçalar çalacak.", origin.title)
        let continuing = now != nil && now!.path.caseInsensitiveCompare(origin.path) == .orderedSame && (audio.isPlaying || audio.isPaused)
            && queue.indices.contains(queueIndex) && queue[queueIndex].path.caseInsensitiveCompare(now!.path) == .orderedSame
        rememberQueue(); radio = session
        if continuing { let head = queue[queueIndex]; queue = [head] + picks; queueIndex = 0; order.reset(queue.count, 0); updateNextTrack(); if view == "queue" { refresh() }; saveSession(); return }
        queue = [origin] + picks; queueIndex = 0; order.reset(queue.count, 0)
        try? await play(origin)
        updateNextTrack(); if view == "queue" { refresh() }; saveSession()
    }
    /// Keeps at least four tracks ahead of the playing one while radio is on.
    func maintainRadio() {
        guard let session = radio, let now else { return }
        if session.history.last.map({ $0.path.caseInsensitiveCompare(now.path) != .orderedSame }) ?? true { session.history.append(now); if session.history.count > 200 { session.history.removeFirst() } }
        guard !session.filling, queueIndex >= 0, queue.count - 1 - queueIndex < Self.radioAhead else { return }
        session.filling = true
        Task {
            let picks = await pickRadio(current: now, origin: session.origin, recent: Array(session.history.suffix(30)), count: Self.radioBatch, excludeQueue: true)
            session.filling = false
            guard radio === session, !picks.isEmpty else { return }
            queue.append(contentsOf: picks); order.reset(queue.count, queueIndex)
            updateNextTrack(); if view == "queue" { refresh() }; saveSession()
        }
    }
    func stopRadio() { guard radio != nil || radioPending != nil else { return }; radio = nil; radioPending = nil }
    /// The queue page's Radio button: stops a running radio (the queue stays), or starts from the playing / selected track.
    func toggleRadio() {
        if radio != nil { stopRadio(); status = tr("Radyo durduruldu; kuyruk olduğu gibi kaldı."); if view == "queue" { refresh() }; saveSession(); return }
        let selected = library.first { selectedPaths.contains($0.path) }
        if let seed = now ?? selected { Task { await startRadio(seed) } }
    }
    func albumRadioSeed(_ key: String) -> Track? {
        AlbumDiscs.order(library.filter { $0.albumKey == key }).max { (listening.stats($0.path)?.playCount ?? 0) < (listening.stats($1.path)?.playCount ?? 0) }
    }
    func restoreRadio(_ seed: String?) {
        guard let seed, let t = library.first(where: { $0.path.caseInsensitiveCompare(seed) == .orderedSame }) else { return }
        let session = RadioSession(t); session.history.append(t); radio = session
    }

    // MARK: Listening statistics page

    var statsRange: StatsRange = .allTime
    var statsSummary = ListeningSummary()
    var statsYears: [Int] = []
    func refreshStatistics() {
        let log = playLog.allEvents, now = Date()
        statsYears = ListeningStatistics.years(log, now: now)
        if case .year(let y) = statsRange, !statsYears.contains(y) { statsRange = .allTime }
        statsSummary = ListeningStatistics.compute(library: library, totals: listening.all, log: log, range: statsRange, now: now)
    }
    func statsLabel(_ r: StatsRange) -> String { switch r { case .allTime: return tr("Tüm zamanlar"); case .last30Days: return tr("Son 30 gün"); case .year(let y): return String(y) } }
    static func listeningTime(_ seconds: Double) -> String {
        let total = Int(max(0, seconds)); let h = total / 3600, m = (total % 3600) / 60
        return h >= 1 ? trn("{0:N0} sa {1} dk", h, m) : trn("{0} dk", Int((max(0, seconds) / 60).rounded()))
    }
    func playFromStatistics(_ tracks: [Track], _ t: Track) async {
        guard !tracks.isEmpty else { return }
        rememberQueue(); stopRadio(); queue = tracks; queueIndex = tracks.firstIndex { $0 === t } ?? 0; order.reset(queue.count, queueIndex)
        try? await play(t)
    }

    /// PagePlay.cs: the tracks the page's shuffle Play button plays.
    func pagePlayTracks() -> [Track] {
        switch view {
        case "albums", "artists": return library
        case "favorites": return favoritesTab == "albums" ? library.filter { favorites.isAlbumFavorite($0.albumKey) } : library.filter { $0.isFavorite }
        case "browse": return browseTracks()
        default: return []
        }
    }
    /// Shuffles the page's tracks once into the queue (Fisher–Yates) and starts at the first; the user's
    /// shuffle setting is left as it is.
    func playPageShuffled() async {
        var tracks = pagePlayTracks()
        guard !tracks.isEmpty else { return }
        for i in stride(from: tracks.count - 1, to: 0, by: -1) { tracks.swapAt(i, Int.random(in: 0...i)) }
        rememberQueue(); stopRadio(); queue = tracks; queueIndex = 0; order.reset(queue.count, 0)
        try? await play(tracks[0])
        if view == "queue" { refresh() }
    }
    func startFromView(_ t: Track) async {
        if view != "queue" { stopRadio(); rememberQueue(); queue = trackRows }
        queueIndex = queue.firstIndex { $0 === t } ?? queue.firstIndex { $0.path == t.path } ?? 0
        order.reset(queue.count, queueIndex)
        try? await play(t)
    }

    func play(_ t: Track, start: Double = 0, paused: Bool = false) async throws {
        status = tr("Ses çözümleniyor · ") + t.title
        signalRaw = tr("Decoder çalışıyor…")
        do {
            try audio.play(t, start: start, paused: paused, preferences: audioPrefs, deviceUID: audioPrefs.automaticOutput ? nil : audioPrefs.deviceId)
            now = t; resumePrepared = false; resumeSeconds = 0
            beginListening(t); showDetails(t)
            signalRaw = audio.signal; status = tr("Çalıyor · ") + t.quality
            isPlaying = audio.isPlaying; isPaused = audio.isPaused; duration = t.seconds; position = start
            updateNextTrack(); saveSession(); updateNowPlayingInfo(); notifyTrackChange(t)
        } catch {
            signalRaw = tr("Oynatma başlatılamadı"); status = error.localizedDescription
            ErrorLog.write("Playback", error, context: t.path)
            alert(error.localizedDescription, title: "Faemyr — " + tr("oynatma"))
            throw error
        }
    }

    func togglePlayback() async {
        if audio.isPlaying || audio.isPaused { audio.toggle(); isPlaying = audio.isPlaying; isPaused = audio.isPaused; updateNowPlayingInfo(); return }
        if resumePrepared, let now { try? await play(now, start: resumeSeconds); return }
        if !selectedPaths.isEmpty, let t = trackRows.first(where: { selectedPaths.contains($0.path) }) { await startFromView(t); return }
        if let now { try? await play(now); return }
        if !queue.isEmpty { queueIndex = 0; order.reset(queue.count, 0); try? await play(queue[0]); return }
        if let first = trackRows.first { await startFromView(first) }
    }

    func advance(natural: Bool) async {
        let next = order.next(queue.count, queueIndex, natural)
        if next >= 0 { queueIndex = next; try? await play(queue[next]) }
        else { audio.stop(); isPlaying = false; isPaused = false; status = tr("Çalma kuyruğu tamamlandı."); updateNowPlayingInfo() }
    }

    func previous() async {
        if position > 3 {
            if resumePrepared && !audio.isPlaying && !audio.isPaused { resumeSeconds = 0 } else { audio.seek(0) }
            return
        }
        let p = order.previous(queueIndex)
        if p >= 0 { queueIndex = p; try? await play(queue[p]) }
    }

    func seek(_ seconds: Double) {
        if audio.isPlaying || audio.isPaused { audio.seek(seconds.clamped(0, duration)); position = seconds; if audio.hasPreloaded { audio.cancelPreload() } }
        else if resumePrepared { resumeSeconds = seconds.clamped(0, duration); position = resumeSeconds }
        updateNowPlayingInfo()
    }

    func toggleShuffle() { preloadAttempt = nil; order.setShuffle(!order.shuffle, queue.count, queueIndex); shuffle = order.shuffle; audio.cancelPreload(); updateNextTrack(); saveSession() }
    func cycleRepeat() { preloadAttempt = nil; order.repeat = RepeatMode(rawValue: (order.repeat.rawValue + 1) % 3)!; repeatMode = order.repeat; audio.cancelPreload(); updateNextTrack(); saveSession() }

    // MARK: Sleep timer

    @ObservationIgnored let sleepTimer = SleepTimer()
    var sleepActive = false
    var sleepDescription = ""
    @ObservationIgnored var sleepFading = false
    @ObservationIgnored var sleepTrack: Track?
    func setSleepTimer(_ mode: SleepTimerMode, minutes: Int = 0) {
        sleepTimer.set(mode, minutes: minutes)
        if !sleepTimer.active { restoreSleepVolume() }
        status = sleepTimer.active ? tr("Uyku zamanlayıcısı kuruldu · ") + describeSleep() : tr("Uyku zamanlayıcısı kapatıldı.")
        updateSleepTimer()
    }
    func describeSleep() -> String {
        switch sleepTimer.mode {
        case .minutes: return trf("{} dk kaldı", max(1, Int(ceil(sleepTimer.deadline.timeIntervalSinceNow / 60))))
        case .endOfTrack: return tr("parça bitince durur")
        case .endOfAlbum: return tr("albüm bitince durur")
        case .endOfQueue: return tr("kuyruk bitince durur")
        case .off: return tr("kapalı")
        }
    }
    /// Called from tick(): touches only the stream gain while the final fade runs; the saved volume is never changed.
    func updateSleepTimer() {
        let desc = describeSleep()
        if sleepActive != sleepTimer.active { sleepActive = sleepTimer.active }
        if sleepDescription != desc { sleepDescription = desc }
        guard sleepTimer.active else { return }
        let playing = audio.isPlaying
        let next = now != nil && queueIndex >= 0 && queueIndex < queue.count ? order.peek(queue.count, queueIndex, true) : -1
        let lastOfQueue = next < 0
        let lastOfAlbum = lastOfQueue || (now != nil && queue.indices.contains(next) && queue[next].albumKey != now!.albumKey)
        let trackRemaining = playing || audio.isPaused ? audio.duration - audio.position : .greatestFiniteMagnitude
        var remaining = sleepTimer.remaining(now: Date(), trackRemaining: trackRemaining, lastOfAlbum: lastOfAlbum, lastOfQueue: lastOfQueue)
        // A track-end fade that already crossed into the next track stops at once instead of starting over.
        if sleepFading && sleepTimer.mode != .minutes, let t = sleepTrack, now !== t { remaining = 0 }
        guard let left = remaining else { return }
        if left <= 0.12 {
            sleepTimer.cancel()
            if playing { audio.pause(); isPlaying = false; isPaused = true }
            restoreSleepVolume(); status = tr("Uyku zamanlayıcısı çalmayı durdurdu."); updateSleepTimer(); return
        }
        guard playing else { return }
        let gain = SleepTimer.gain(left)
        if gain < 1 { if !sleepFading { sleepTrack = now }; sleepFading = true; audio.streamGain = Float(gain) }
        else if sleepFading { restoreSleepVolume() }
    }
    func restoreSleepVolume() { sleepTrack = nil; guard sleepFading else { return }; sleepFading = false; audio.streamGain = 1 }

    func setVolume(_ v: Double) { playerPrefs.volume = v.clamped(0, 1); audio.volume = Float(playerPrefs.volume); if v > 0 && playerPrefs.muted { playerPrefs.muted = false; audio.muted = false } }
    func toggleMute() { playerPrefs.muted.toggle(); audio.muted = playerPrefs.muted; playerPrefs.save() }

    func preloadNext() {
        let i = order.peek(queue.count, queueIndex, true)
        guard i >= 0, i < queue.count else { return }
        _ = audio.preloadNext(queue[i])
    }
    func gaplessAdvanced(_ t: Track) {
        let n = order.next(queue.count, queueIndex, true)
        if n >= 0 { queueIndex = n }
        now = t; beginListening(t); showDetails(t); signalRaw = audio.signal
        duration = t.seconds; updateNextTrack(); saveSession(); updateNowPlayingInfo(); notifyTrackChange(t)
    }

    func updateNextTrack() {
        guard let now, queueIndex >= 0, queueIndex < queue.count, queue[queueIndex].path.caseInsensitiveCompare(now.path) == .orderedSame else { nextTrack = nil; return }
        let i = order.peek(queue.count, queueIndex, true)
        nextTrack = i >= 0 && i < queue.count ? queue[i] : nil
    }

    // MARK: Queue editing (QueueManagement.cs)

    func rememberQueue() { queueUndo.append((queue, queueIndex)); if queueUndo.count > 20 { queueUndo.removeFirst() } }
    func enqueue(_ tracks: [Track], next playNext: Bool) {
        guard !tracks.isEmpty else { return }
        rememberQueue()
        let copies = tracks.map { $0 }
        if playNext && queueIndex >= 0 {
            queue.insert(contentsOf: copies, at: min(queue.count, queueIndex + 1))
            order.reset(queue.count, queueIndex)
            order.prioritize(Array(queueIndex + 1 ..< queueIndex + 1 + copies.count))
        } else {
            queue.append(contentsOf: copies)
            order.reset(queue.count, queueIndex)
        }
        audio.cancelPreload()
        status = playNext ? tr("Hemen sonra çalacak: ") + "\(tracks.count)" + tr(" parça") : "\(tracks.count)" + tr(" parça sıraya eklendi.")
        if view == "queue" { refresh() }; updateNextTrack(); saveSession()
    }
    func removeFromQueue(_ paths: Set<String>) {
        rememberQueue()
        let current = queueIndex >= 0 && queueIndex < queue.count ? queue[queueIndex] : nil
        queue.removeAll { paths.contains($0.path) && $0 !== current }
        queueIndex = current.flatMap { c in queue.firstIndex { $0 === c } } ?? -1
        order.reset(queue.count, queueIndex); audio.cancelPreload(); refresh(); saveSession()
    }
    func clearQueue() { stopRadio(); rememberQueue(); queue.removeAll(); queueIndex = -1; order.reset(0, -1); audio.cancelPreload(); status = tr("Kuyruk temizlendi."); refresh(); saveSession() }
    func undoQueue() {
        guard let (q, i) = queueUndo.popLast() else { return }
        stopRadio()
        queue = q; queueIndex = i
        if let now, let j = queue.firstIndex(where: { $0.path == now.path }) { queueIndex = j }
        order.reset(queue.count, queueIndex); audio.cancelPreload(); refresh(); saveSession()
    }

    // MARK: Listening history

    /// Each listening session becomes one line in the local play log (listening-log.jsonl). On a crossfade the
    /// incoming track becomes current at the handover, so the outgoing listen closes there with the seconds actually
    /// heard while playing (paused or skipped time never counts) and the incoming one counts from its own start.
    func beginListening(_ t: Track) {
        if let e = tracker.begin(t, position: audio.position) { playLog.add(e) }
        scrobbleSession = nil
        _ = listening.get(t)
        maintainRadio()
    }
    /// Sessions shorter than a second (a skipped track) are not recorded.
    func finishListening() { if let e = tracker.finish() { playLog.add(e) } }
    func updateListening() {
        if let t = tracker.track {
            let r = tracker.update(position: audio.position, playing: audio.isPlaying)
            if r.delta > 0 { listening.add(t, r.delta, counted: r.countedNow); updateScrobble(t) }
        }
        if Date().timeIntervalSince(lastHistorySave) >= 30 { saveListening(); lastHistorySave = Date(); saveSession() }
    }
    func saveListening() { listening.save(); try? playLog.save() }

    // MARK: Scrobbling (ScrobbleView.cs)

    func startScrobbling() {
        let center = scrobbler
        Task {
            await center.setOnChange { Task { @MainActor [weak self] in await self?.refreshScrobbleState() } }
            await center.start()
            await refreshScrobbleState()
        }
    }
    func refreshScrobbleState() async { scrobbleConnected = await scrobbler.connected; scrobbleRevision += 1 }
    /// Called from the listening timer with the time actually heard so far. Nothing happens without an account.
    func updateScrobble(_ t: Track) {
        guard scrobbleConnected else { return }
        if scrobbleSession == nil || scrobbleSession!.track !== t { scrobbleSession = ScrobbleSession(t) }
        let r = scrobbleSession!.update(listened: tracker.listened)
        guard r.nowPlaying || r.scrobble else { return }
        let item = ScrobbleRule.from(t, started: tracker.started), center = scrobbler
        Task { if r.nowPlaying { await center.nowPlaying(item) }; if r.scrobble { await center.enqueue(item) } }
    }

    // MARK: Details / lyrics

    var inspected: Track?
    func showDetails(_ t: Track) {
        inspected = t
        selectLyrics(t)
        if view == "artist" { }
    }
    func detailsFor(_ t: Track) -> [MetadataField] {
        var f = [MetadataField("Dosya", t.audioPath), MetadataField("Sanatçı", t.artist), MetadataField("Albüm", t.album), MetadataField("Biçim", t.quality),
                 MetadataField("Ortalama bitrate", t.bitRateSource.isEmpty ? t.bitRateLabel : t.bitRateLabel + " · " + tr(t.bitRateSource)), MetadataField("Süre", t.duration)]
        if !t.wavPackInfo.isEmpty { f.append(MetadataField(tr("WavPack — decoder raporu"), t.wavPackInfo)) }
        f += t.fields
        return f.filter { panel.isVisible($0.key) }
    }
    func coverPath(_ t: Track?) -> String? {
        guard let t else { return nil }
        if t.cover.fileExists { return t.cover }
        return library.first { $0.albumKey == t.albumKey && $0.cover.fileExists }?.cover
    }

    func selectLyrics(_ t: Track) {
        lyricsTask?.cancel()
        lyricsDocument = nil; lyricLines = []; lyricActive = -1; lyricsStatus = tr("Yerel sözler kontrol ediliyor…"); lyricsBusy = true
        let service = lyricsService
        lyricsTask = Task {
            let doc = await service.local(t)
            guard !Task.isCancelled, now === t || inspected === t else { return }
            lyricsDocument = doc; lyricLines = doc?.lines ?? []; lyricActive = -2
            lyricsStatus = doc == nil ? tr("Dosyada söz yok. İnternette arayabilirsin.") : lyricsDescription(doc!)
            lyricsBusy = false
            // A playing track with no lyrics in the file or cache is searched online once, after a short
            // delay so skipping through tracks only searches the one that keeps playing (LyricsPanel.cs).
            if doc == nil, now === t, lyricsPrefs.autoSearch, !AppBrand.offline("LYRICS"),
               !t.title.trimmingCharacters(in: .whitespaces).isEmpty, !t.artist.trimmingCharacters(in: .whitespaces).isEmpty,
               !(await service.wasAutoSearched(t)) {
                try? await Task.sleep(nanoseconds: 1_500_000_000)
                guard !Task.isCancelled, now === t, lyricsDocument == nil else { return }
                fetchLyrics(automatic: true)
            }
        }
    }
    /// Online provider names (LRCLIB, lyrics.ovh) are not shown; local sources keep their label.
    func lyricsDescription(_ d: LyricsDocument) -> String {
        let kind = d.instrumental ? tr(" · Enstrümantal") : !d.synced.isEmpty ? tr(" · Zamanlı sözler") : tr(" · Düz sözler")
        return LyricsService.isOnline(d) ? String(kind.dropFirst(3)) : tr(d.source) + kind
    }
    func fetchLyrics(automatic: Bool = false) {
        guard let t = now ?? inspected else { return }
        lyricsBusy = true; lyricsStatus = automatic ? tr("Dosyada söz yok. İnternette aranıyor…") : tr("Şarkı sözleri aranıyor…")
        let service = lyricsService
        lyricsTask?.cancel()
        lyricsTask = Task {
            do {
                let doc = try await service.fetch(t)
                // The provider answered (found or not): never search this track automatically again.
                // Network errors throw above and leave it eligible for a later play.
                await service.markAutoSearched(t)
                guard !Task.isCancelled else { return }
                let localShown = lyricsDocument.map { $0.hasLyrics && !LyricsService.isOnline($0) } ?? false
                // Never replace the file's own lyrics with an online result that is not timed.
                if localShown && !LyricsService.isSynced(doc) {
                    lyricsStatus = tr("İnternette zamanlı söz bulunamadı. Dosyadaki sözler gösteriliyor.")
                } else if let doc {
                    lyricsDocument = doc; lyricLines = doc.lines; lyricActive = -2; lyricsStatus = lyricsDescription(doc)
                    do { try await service.save(t, doc) } catch { lyricsStatus = lyricsDescription(doc) + tr(" · Çevrimdışı kaydedilemedi.") }
                } else { lyricsStatus = automatic ? tr("Dosyada söz yok; internette de eşleşen söz bulunamadı.") : tr("Bu kayıtla eşleşen söz bulunamadı.") }
            } catch is URLError { lyricsStatus = tr("İnternet bağlantısı veya söz servisine erişim yok. Yeniden deneyebilirsin.") }
            catch { lyricsStatus = error.localizedDescription }
            lyricsBusy = false
        }
    }
    func updateLyricsPlayback() {
        guard !lyricLines.isEmpty else { return }
        let active = isPlaying || isPaused ? Lrc.active(lyricLines, position) : -1
        if active != lyricActive { lyricActive = active }
    }

    // MARK: Library scanning

    func addFolder() {
        let p = NSOpenPanel(); p.canChooseDirectories = true; p.canChooseFiles = false; p.allowsMultipleSelection = true
        p.message = tr("Müzik arşivinin klasörünü seç"); p.prompt = tr("Seç")
        guard p.runModal() == .OK else { return }
        let paths = p.urls.map(\.path)
        for path in paths { store?.addRoot(path) }
        roots = store?.roots() ?? roots; ErrorLog.musicRoots = roots
        startWatching()
        Task { await scan(paths) }
    }
    func removeRoot(_ path: String) {
        store?.removeRoot(path); roots = store?.roots() ?? []; ErrorLog.musicRoots = roots
        let prefix = path.hasSuffix("/") ? path : path + "/"
        let gone = library.filter { $0.audioPath.hasPrefix(prefix) }
        store?.deleteMany(gone.map(\.path))
        let goneSet = Set(gone.map(\.path)); library.removeAll { goneSet.contains($0.path) }
        startWatching(); refresh()
    }
    func rescan(force: Bool = false) { guard !scanning else { return }; if roots.isEmpty { addFolder(); return }; Task { await scan(roots, force: force) } }
    func cancelScan() { scanTask?.cancel() }

    nonisolated static func walk(_ roots: [String]) -> [(String, Int64)] {
        var result: [(String, Int64)] = []; var seen = Set<String>()
        for root in roots {
            guard let e = FileManager.default.enumerator(at: URL(fileURLWithPath: root), includingPropertiesForKeys: [.contentModificationDateKey, .isRegularFileKey, .isSymbolicLinkKey], options: [.skipsHiddenFiles, .skipsPackageDescendants]) else { continue }
            for case let url as URL in e {
                let ext = url.pathExtension.lowercased()
                guard MetadataReader.extensions.contains(ext) else { continue }
                let path = url.path; guard seen.insert(path.lowercased()).inserted else { continue }
                let date = (try? url.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantPast
                result.append((path, Ticks.from(date)))
            }
        }
        return result.sorted { ($0.0.pathExtLower == "cue" ? 0 : 1) < ($1.0.pathExtLower == "cue" ? 0 : 1) }
    }

    func scan(_ scanRoots: [String], force: Bool = false, quiet: Bool = false) async {
        guard !scanning else { return }
        scanning = true
        let task = Task { await performScan(scanRoots, force: force, quiet: quiet) }
        scanTask = task
        await task.value
        scanning = false; scanTask = nil
        refresh()
    }

    func performScan(_ scanRoots: [String], force: Bool, quiet: Bool) async {
        var errors: [String] = []; var added = 0
        let files = await Task.detached { Self.walk(scanRoots) }.value
        var lookup: [String: Track] = [:]; for t in library { lookup[t.path.lowercased()] = t }
        let known = Set(lookup.keys); var fresh: [Track] = []
        var covered = Set<String>()
        let covers = Paths.file("covers")
        var pending: [String] = []
        for (path, modified) in files {
            if covered.contains(path.lowercased()) { continue }
            if !force, path.pathExtLower != "cue", let old = lookup[path.lowercased()], old.modified == modified { continue }
            pending.append(path)
        }
        var done = 0; var lastRefresh = Date()
        var index = 0
        while index < pending.count && !Task.isCancelled {
            let batch = Array(pending[index..<min(index + 4, pending.count)]); index += batch.count
            var results: [(String, Result<[Track], Error>)] = []
            let tasks = batch.map { p in
                Task.detached(priority: .utility) { () -> (String, Result<[Track], Error>) in
                    do { return (p, .success(try await MetadataReader.readLibraryFile(p, covers: covers))) } catch { return (p, .failure(error)) }
                }
            }
            for t in tasks { results.append(await t.value) }
            for (path, result) in results {
                done += 1
                status = trf("Taranıyor {}/{} · {}", numberText(done), numberText(pending.count), (path as NSString).lastPathComponent)
                switch result {
                case .success(let tracks):
                    if covered.contains(path.lowercased()) { break }
                    applyImported(path, tracks)
                    fresh += tracks.filter { !known.contains($0.path.lowercased()) }
                    for t in tracks { lookup[t.path.lowercased()] = t; if t.isCue { covered.insert(t.audioPath.lowercased()) } }
                    added += tracks.count
                case .failure(let e): errors.append(path + ": " + e.localizedDescription)
                }
            }
            if Date().timeIntervalSince(lastRefresh) > 0.9 { refresh(); lastRefresh = Date() }
        }
        if !Task.isCancelled { reconcile(scanRoots, present: Set(files.map { $0.0.lowercased() }), added: fresh) }
        if !errors.isEmpty {
            try? errors.joined(separator: "\n").write(toFile: Paths.file("scan-errors.txt"), atomically: true, encoding: .utf8)
            ErrorLog.note("Scan", trf("{} dosya okunamadı", errors.count) + "\n" + errors.prefix(40).joined(separator: "\n"))
        }
        status = Task.isCancelled ? trf("Tarama durduruldu · {} parça kaydedildi.", added) : trf("Tarama tamamlandı · {} yeni/güncel parça · {} uyarı", added, errors.count)
        if quiet && added == 0 && errors.isEmpty { status = "" }
    }

    func applyImported(_ input: String, _ tracks: [Track]) {
        guard !tracks.isEmpty, let store else { return }
        for t in tracks { tagOverrides.apply(t) }   // app-only tag edits survive a rescan
        var affected = Set(tracks.map { $0.albumArtist + "\u{1f}" + $0.album })
        var removed: [String] = []
        if tracks[0].isCue {
            let ids = Set(tracks.map { $0.path.lowercased() })
            for old in library where old.cueSheetPath.caseInsensitiveCompare(input) == .orderedSame && !ids.contains(old.path.lowercased()) { removed.append(old.path) }
            for source in Set(tracks.map { $0.audioPath.lowercased() }) {
                let referenced = favorites.isTrackFavorite(source) || playlists.contains { $0.tracks.contains { $0.lowercased() == source } } || queue.contains { $0.path.lowercased() == source }
                if !referenced { for old in library where !old.isCue && old.path.lowercased() == source { removed.append(old.path) } }
            }
        }
        let byPath = Set(tracks.map { $0.path.lowercased() })
        for old in library where byPath.contains(old.path.lowercased()) {
            if let n = tracks.first(where: { $0.path.lowercased() == old.path.lowercased() }), old.addedAt > Date(timeIntervalSince1970: 0) { n.addedAt = old.addedAt }
            affected.insert(old.albumArtist + "\u{1f}" + old.album)
        }
        let removedSet = Set(removed.map { $0.lowercased() })
        library.removeAll { byPath.contains($0.path.lowercased()) || removedSet.contains($0.path.lowercased()) }
        if !removed.isEmpty { store.deleteMany(removed) }
        for t in tracks { favorites.apply(t); _ = listening.get(t) }
        library.append(contentsOf: tracks); store.saveMany(tracks)
        let changed = AlbumGrouping.apply(library.filter { affected.contains($0.albumArtist + "\u{1f}" + $0.album) })
        if !changed.isEmpty { store.saveMany(changed); favorites.migrateAlbumEditions(library) }
    }

    /// LibrarySync: drop tracks whose files were deleted under a scanned, still-mounted root.
    func reconcile(_ scanRoots: [String], present: Set<String>, added: [Track] = []) {
        var gone: [Track] = []
        for t in library {
            let path = t.audioPath
            guard scanRoots.contains(where: { path.hasPrefix($0.hasSuffix("/") ? $0 : $0 + "/") }) else { continue }
            if present.contains(path.lowercased()) || path.fileExists { continue }
            if path.hasPrefix("/Volumes/") { let vol = "/Volumes/" + (path.dropFirst(9).split(separator: "/").first ?? ""); if !vol.fileExists { continue } }
            gone.append(t)
        }
        guard !gone.isEmpty else { return }
        relocateTagOverrides(TrackRelocation.moves(gone: gone, added: added))
        let set = Set(gone.map { $0.path })
        store?.deleteMany(Array(set)); library.removeAll { set.contains($0.path) }
        queue.removeAll { set.contains($0.path) }
        if let now, set.contains(now.path) { audio.stop(); self.now = nil }
        queueIndex = min(queueIndex, queue.count - 1); order.reset(queue.count, queueIndex)
    }

    func startWatching() {
        watcher?.stop()
        guard !roots.isEmpty else { watcher = nil; return }
        watcher = FolderWatcher(paths: roots) { [weak self] in
            Task { @MainActor in guard let self, !self.scanning else { return }; await self.scan(self.roots, quiet: true) }
        }
    }

    // MARK: Playlists

    func savePlaylists() {
        playlistStore?.items = playlists
        do { try playlistStore?.save() } catch { alert(tr("Çalma listesi kaydedilemedi: ") + error.localizedDescription) }
    }
    func addToPlaylist(_ p: LocalPlaylist, _ tracks: [Track]) {
        var known = Set(p.tracks.map { $0.lowercased() })
        for t in tracks where known.insert(t.path.lowercased()).inserted { p.tracks.append(t.path) }
        savePlaylists(); refresh()
    }
    func deletePlaylist(_ p: LocalPlaylist) {
        let a = NSAlert(); a.messageText = tr("Çalma listesini sil"); a.informativeText = trf("“{}” çalma listesi silinsin mi? Müzik dosyaların korunur.", p.name)
        a.addButton(withTitle: tr("Sil")); a.addButton(withTitle: tr("Vazgeç"))
        guard a.runModal() == .alertFirstButtonReturn else { return }
        playlists.removeAll { $0 === p }; savePlaylists(); view = "playlists"; refresh()
    }

    // MARK: Artist profile

    func loadArtistProfile() {
        let name = artistName
        artistPhotoPath = ArtistPhotoStore.shared.cachedImagePath(name); artistBiography = nil; artistPhotoCredit = nil
        Task {
            if photoPrefs.enabled && !photoPrefs.usesAlbumCover(name), let p = await ArtistPhotoStore.shared.get(name) {
                if artistName == name { artistPhotoPath = ArtistPhotoStore.shared.imagePath(p); artistPhotoCredit = p.file.isEmpty ? nil : p }
            }
        }
        let language = L.current
        artistBiographyText = tr("Wikipedia bilgileri yükleniyor…")
        biographyTask?.cancel()
        biographyTask = Task {
            do {
                let bio = try await ArtistBiographyService.shared.get(name, language)
                guard !Task.isCancelled, artistName == name, view == "artist", L.current == language else { return }
                artistBiography = bio
                artistBiographyText = (bio?.text.isEmpty == false) ? bio!.text : tr("Bu sanatçı için seçili dilde Wikipedia özeti bulunamadı.")
            } catch {
                guard !Task.isCancelled, artistName == name else { return }
                artistBiographyText = tr("Wikipedia'ya şu anda ulaşılamıyor. Profili yeniden açarak tekrar deneyebilirsin.")
            }
        }
    }

    // Hooks implemented in MediaControls.swift
    func updateNowPlayingInfo() { MediaControls.shared.update(self) }
    func notifyTrackChange(_ t: Track) { }
}
