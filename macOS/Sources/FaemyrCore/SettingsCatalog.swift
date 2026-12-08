import Foundation

// The settings window's structure (SettingsWindow.cs / SettingsKit.cs, v0.10.55): nine categories, each made of
// groups; every setting is one row in a group's card. Groups marked advanced go into the category's closed
// "Gelişmiş" part. The catalog is plain data so the self-test can check that every preference the app reads has
// exactly one row and that search finds it. The app draws each row's control by its id.

public struct SettingsCategory: Sendable, Identifiable {
    public let id: String, title: String, summary: String, icon: String
}

public struct SettingsGroupInfo: Sendable, Identifiable {
    public let id: String, category: String, title: String, advanced: Bool
}

public struct SettingsEntry: Sendable, Identifiable {
    public let id: String, group: String
    /// Turkish source text; English comes from `english` or the translation table.
    public let title: String, summary: String, details: String
    let englishTitle: String?, englishSummary: String?, englishDetails: String?
    /// Preference keys this row changes, as "file.json:Key" ("file.json:*" for a file that is a single value).
    public let keys: [String]
    /// Wide controls (lists, editors) sit under the name instead of beside it.
    public let below: Bool

    public var displayTitle: String { L.current == "en" ? englishTitle ?? L.inEnglish(title) : title }
    public var displaySummary: String { L.current == "en" ? englishSummary ?? L.inEnglish(summary) : summary }
    public var displayDetails: String { L.current == "en" ? englishDetails ?? L.inEnglish(details) : details }
    /// Everything search looks at, in both languages.
    public var searchText: String {
        [title, summary, details, englishTitle ?? L.inEnglish(title), englishSummary ?? L.inEnglish(summary), englishDetails ?? L.inEnglish(details)].joined(separator: "\n")
    }
}

public enum SettingsCatalog {
    public static let categories: [SettingsCategory] = [
        .init(id: "general", title: "Genel", summary: "Dil, açılış, mini oynatıcı ve klavye kısayolları", icon: "settings"),
        .init(id: "appearance", title: "Görünüm", summary: "Tema, renkler ve yazılar", icon: "palette"),
        .init(id: "layout", title: "Düzen", summary: "Menü, galeriler, parça listeleri ve sağ panel", icon: "layout"),
        .init(id: "player", title: "Oynatıcı", summary: "Alt oynatıcı, sinyal yolu, görselleştirici ve şarkı sözleri", icon: "play"),
        .init(id: "audio", title: "Ses", summary: "Çıkış aygıtı, çıkış modu, geçişler ve ses seviyesi", icon: "volume"),
        .init(id: "equalizer", title: "Ekolayzır", summary: "Parametrik ekolayzır ve kulaklık crossfeed'i", icon: "equalizer"),
        .init(id: "library", title: "Müzik arşivi", summary: "Klasörler, etiketler, sanatçı fotoğrafları ve söz servisleri", icon: "music"),
        .init(id: "accounts", title: "Hesaplar", summary: "Last.fm ve ListenBrainz scrobbling", icon: "account"),
        .init(id: "maintenance", title: "Bakım", summary: "Güncellemeler, yedekler, tanılama ve lisanslar", icon: "tools"),
    ]

    public static let groups: [SettingsGroupInfo] = [
        .init(id: "language", category: "general", title: "Dil", advanced: false),
        .init(id: "startup", category: "general", title: "Açılış", advanced: false),
        .init(id: "desktop", category: "general", title: "Mini oynatıcı ve bildirimler", advanced: false),
        .init(id: "shortcuts", category: "general", title: "Klavye kısayolları", advanced: false),
        .init(id: "theme", category: "appearance", title: "Tema", advanced: false),
        .init(id: "colors", category: "appearance", title: "Renkler", advanced: false),
        .init(id: "background", category: "appearance", title: "Albüm ve çalma listesi arka planı", advanced: false),
        .init(id: "typography", category: "appearance", title: "Yazılar", advanced: false),
        .init(id: "sidebar", category: "layout", title: "Sol menü", advanced: false),
        .init(id: "gallery", category: "layout", title: "Galeriler", advanced: false),
        .init(id: "cards", category: "layout", title: "Kartlar ve köşeler", advanced: false),
        .init(id: "tracklist", category: "layout", title: "Parça listeleri", advanced: false),
        .init(id: "rightPanel", category: "layout", title: "Sağ panel", advanced: false),
        .init(id: "panel", category: "layout", title: "Sağ panelde görünenler", advanced: false),
        .init(id: "scrolling", category: "layout", title: "Kaydırma çubukları", advanced: true),
        .init(id: "bottomPlayer", category: "player", title: "Alt oynatıcı", advanced: false),
        .init(id: "signal", category: "player", title: "Sinyal yolu", advanced: false),
        .init(id: "visualizer", category: "player", title: "Görselleştirici", advanced: false),
        .init(id: "lyrics", category: "player", title: "Şarkı sözleri", advanced: false),
        .init(id: "fullscreen", category: "player", title: "Tam ekran", advanced: false),
        .init(id: "output", category: "audio", title: "Çıkış", advanced: false),
        .init(id: "transitions", category: "audio", title: "Geçişler", advanced: false),
        .init(id: "volume", category: "audio", title: "Ses seviyesi", advanced: false),
        .init(id: "pcm", category: "audio", title: "PCM uyumluluğu", advanced: true),
        .init(id: "parametric", category: "equalizer", title: "Parametrik ekolayzır", advanced: false),
        .init(id: "crossfeed", category: "equalizer", title: "Kulaklık crossfeed'i", advanced: false),
        .init(id: "folders", category: "library", title: "Klasörler", advanced: false),
        .init(id: "tags", category: "library", title: "Etiketler", advanced: false),
        .init(id: "artistPhotos", category: "library", title: "Sanatçı fotoğrafları", advanced: false),
        .init(id: "lyricsServices", category: "library", title: "Şarkı sözleri", advanced: false),
        .init(id: "scrobbling", category: "accounts", title: "Scrobbling", advanced: false),
        .init(id: "lastfm", category: "accounts", title: "Last.fm", advanced: false),
        .init(id: "listenbrainz", category: "accounts", title: "ListenBrainz", advanced: false),
        .init(id: "updates", category: "maintenance", title: "Güncellemeler", advanced: false),
        .init(id: "backups", category: "maintenance", title: "Yedekler", advanced: false),
        .init(id: "diagnostics", category: "maintenance", title: "Tanılama", advanced: false),
        .init(id: "about", category: "maintenance", title: "Hakkında ve lisanslar", advanced: false),
    ]

    /// Older section names (menus, the update badge, snapshots) open the category that now holds them.
    public static let aliases: [String: (category: String, group: String)] = [
        "colors": ("appearance", "colors"), "typography": ("appearance", "typography"), "desktop": ("general", "desktop"),
        "panel": ("layout", "panel"), "lyrics": ("player", "lyrics"), "artistPhotos": ("library", "artistPhotos"), "scrobbling": ("accounts", "scrobbling"),
    ]

    static let I = "interface-settings.json:", A = "appearance.json:", P = "panel-settings.json:", S = "signal-display.json:", AU = "audio-settings.json:"
    static let EQ = "equalizer.json:", LY = "lyrics-settings.json:", AP = "artist-photo-settings.json:", PL = "player-settings.json:"

    static func e(_ id: String, _ group: String, _ title: String, _ summary: String = "", _ keys: [String] = [], below: Bool = false, details: String = "",
                  en: (String, String)? = nil, enDetails: String? = nil) -> SettingsEntry {
        SettingsEntry(id: id, group: group, title: title, summary: summary, details: details, englishTitle: en?.0, englishSummary: en?.1, englishDetails: enDetails, keys: keys, below: below)
    }

    public static let entries: [SettingsEntry] = [
        // Genel
        e("language", "language", "Dil", "Dil değişikliği Faemyr yeniden başlatıldığında uygulanır.", ["language.json:*"], en: ("Language", "A language change applies when Faemyr restarts.")),
        e("autoPlay", "startup", "Açılışta son parçayı otomatik çal", "Faemyr açıldığında kaldığın yerden çalmaya devam eder.", [PL + "AutoPlayOnStartup"],
          en: ("Play the last track automatically at startup", "Faemyr continues where you left off when it opens.")),
        e("miniPlayer", "desktop", "Mini oynatıcı", "Her zaman üstte duran küçük bir oynatıcı penceresi.", en: ("Mini player", "A small player window that stays on top.")),
        e("mediaKeys", "desktop", "Medya tuşları ve Denetim Merkezi", "Klavyedeki medya tuşları, AirPods kontrolleri ve Denetim Merkezi’ndeki “Şimdi Çalıyor” kartı Faemyr’i yönetir.",
          en: ("Media keys and Control Center", "Media keys, AirPods controls and the Now Playing card in Control Center control Faemyr.")),
        e("shortcuts", "shortcuts", "Klavye kısayolları", "Boşluk çal/duraklat, ⌘F ara, ⌘, ayarlar, ⌘1–6 sayfalar, ⌘[ geri.",
          details: "⌘O müzik klasörü seç · ⌘R yeniden tara · ⌘\\ sağ paneli göster/gizle · Esc tam ekrandan çık · ⌘F ayarlarda da arama kutusuna gider.",
          en: ("Keyboard shortcuts", "Space play/pause, ⌘F search, ⌘, settings, ⌘1–6 pages, ⌘[ back."),
          enDetails: "⌘O choose a music folder · ⌘R rescan · ⌘\\ show/hide the right panel · Esc leaves full screen · ⌘F also goes to the search box in settings."),
        // Görünüm
        e("theme", "theme", "Tema", "Renk paletinin temeli; renkleri aşağıda tek tek değiştirebilirsin.", ["theme.json:*"], en: ("Theme", "The base palette; you can change single colours below.")),
        e("moduleTransparency", "theme", "Modül saydamlığı", "Yan paneller ve oynatıcı kutuları, bulanık albüm arka planını hafifçe geçirir.", [A + "ModuleTransparency"],
          en: ("Module transparency", "Side panels and player boxes let the blurred album background through slightly.")),
        e("colorRoles", "colors", "Renk", "Bir renk rolü seç; hazır renklerden birini, onaltılık değeri ya da renk seçiciyi kullan.", [A + "Accent", A + "PlayingColor", A + "Colors"], below: true,
          en: ("Colour", "Pick a colour role, then a preset colour, a hex value or the colour picker.")),
        e("listOpacity", "colors", "Parça listesi zemini", "Parça listesinin arkasındaki zeminin yoğunluğu.", [A + "ListOpacity"], en: ("Track list background", "How solid the area behind the track list is.")),
        e("listBlur", "colors", "Liste bulanıklığı", "Parça listesinin arkasındaki bulanıklık.", [A + "BlurRadius"], en: ("List blur", "Blur behind the track list.")),
        e("resetColors", "colors", "Tümünü sıfırla", "Renkleri ve zemin ayarlarını temanın varsayılanlarına döndürür.", en: ("Reset all", "Returns colours and background settings to the theme's defaults.")),
        e("artworkBackground", "background", "Kapak renklerini ve görselini arka plana yay", "Albüm ve çalma listesi sayfalarında kapak arka planı oluşturur.", [I + "AlbumArtworkBackground"],
          en: ("Spread cover colours and artwork into the background", "Album and playlist pages get a cover background.")),
        e("artworkOpacity", "background", "Arka plan kapak görünürlüğü", "", [I + "ArtworkOpacity"], en: ("Background cover visibility", "")),
        e("artworkBlur", "background", "Arka plan kapak bulanıklığı", "", [I + "ArtworkBlur"], en: ("Background cover blur", "")),
        e("font", "typography", "Uygulama yazı tipi", "Arayüzün tamamında kullanılan yazı ailesi.", [I + "FontFamily"], en: ("App font", "The type family used throughout the interface.")),
        e("fontScale", "typography", "Genel yazı ölçeği", "", [I + "FontScale"], en: ("Overall text scale", "")),
        e("pageTitle", "typography", "Sayfa başlığı boyutu", "", [I + "PageTitleSize"], en: ("Page title size", "")),
        e("albumTitle", "typography", "Albüm adı boyutu", "", [I + "AlbumTitleSize"], en: ("Album title size", "")),
        e("lyricsSize", "typography", "Şarkı sözü boyutu", "", [I + "LyricsFontSize"], en: ("Lyrics size", "")),
        e("resetTypography", "typography", "Yazıları sıfırla", "Yazı tipini ve yazı boyutlarını varsayılana döndürür.", en: ("Reset text", "Returns the font and text sizes to their defaults.")),
        // Düzen
        e("sidebarWidth", "sidebar", "Sol menü genişliği", "", [I + "SidebarWidth"], en: ("Left menu width", "")),
        e("navigationHeight", "sidebar", "Menü düğmesi yüksekliği", "", [I + "NavigationHeight"], en: ("Menu button height", "")),
        e("navigationGap", "sidebar", "Menü düğmesi aralığı", "", [I + "NavigationGap"], en: ("Menu button spacing", "")),
        e("navigationItems", "sidebar", "Menüde görünen sayfalar", "Albümler, Sanatçılar, Tüm parçalar, Favoriler, Çalma listeleri, Çalma kuyruğu.", [I + "HiddenNavigation"], below: true,
          en: ("Pages shown in the menu", "Albums, Artists, All tracks, Favourites, Playlists, Play queue.")),
        e("contentPadding", "gallery", "İç kenar boşluğu", "", [I + "ContentPadding"], en: ("Inner margin", "")),
        e("albumColumns", "gallery", "Bir sıradaki albüm sayısı", "", [I + "AlbumColumns"], en: ("Albums per row", "")),
        e("artistColumns", "gallery", "Bir sıradaki sanatçı sayısı", "", [I + "ArtistColumns"], en: ("Artists per row", "")),
        e("playlistColumns", "gallery", "Bir sıradaki çalma listesi sayısı", "", [I + "PlaylistColumns"], en: ("Playlists per row", "")),
        e("cardGap", "gallery", "Kartlar arasındaki boşluk", "", [I + "CardGap"], en: ("Space between cards", "")),
        e("libraryStats", "gallery", "Arşiv istatistiklerini göster", "Sayfa başlığının altında parça ve albüm sayıları.", [I + "ShowLibraryStats"],
          en: ("Show library statistics", "Track and album counts under the page title.")),
        e("resetLayout", "gallery", "Düzeni sıfırla", "Menü, galeri, kart ve köşe boyutlarını varsayılana döndürür.", en: ("Reset layout", "Returns menu, gallery, card and corner sizes to their defaults.")),
        e("cardRadius", "cards", "Kart ve kapak köşeleri", "", [I + "CardRadius"], en: ("Card and cover corners", "")),
        e("buttonRadius", "cards", "Düğme ve menü köşeleri", "", [I + "ButtonRadius"], en: ("Button and menu corners", "")),
        e("panelRadius", "cards", "Oynatıcı kutusu köşeleri", "", [I + "PanelRadius"], en: ("Player box corners", "")),
        e("coverMaximum", "cards", "Albüm kapağı en büyük boyutu", "", [I + "CoverMaximum"], en: ("Largest album cover size", "")),
        e("cardDetails", "cards", "Kartların sanatçı ve parça bilgisini göster", "", [I + "ShowCardDetails"], en: ("Show artist and track details on cards", "")),
        e("circularArtists", "cards", "Sanatçı kapaklarını daire şeklinde göster", "", [I + "CircularArtists"], en: ("Show artist images as circles", "")),
        e("albumQuality", "cards", "Albüm ses bilgisi kutusunu göster", "", [I + "ShowAlbumQuality"], en: ("Show the album audio info box", "")),
        e("albumActionHeight", "cards", "Albüm oynatma düğmesi yüksekliği", "", [I + "AlbumActionHeight"], en: ("Album play button height", "")),
        e("rowHeight", "tracklist", "Parça satırı yüksekliği", "", [I + "RowHeight"], en: ("Track row height", "")),
        e("alternatingRows", "tracklist", "Alternatif satır rengi kullan", "", [I + "AlternatingRows"], en: ("Use alternating row colours", "")),
        e("trackFavorites", "tracklist", "Parça kalplerini göster", "", [I + "ShowTrackFavorites"], en: ("Show track hearts", "")),
        e("trackNumbers", "tracklist", "Parça numarası ve oynatma simgesini göster", "", [I + "ShowTrackNumbers"], en: ("Show track number and play icon", "")),
        e("ratings", "tracklist", "Yıldızları göster", "", [I + "ShowRatings"], en: ("Show stars", "")),
        e("artists", "tracklist", "Sanatçı sütununu göster", "", [I + "ShowArtists"], en: ("Show the artist column", "")),
        e("artistsInAlbums", "tracklist", "Albüm içinde de sanatçı sütununu göster", "", [I + "ArtistsInAlbums"], en: ("Show the artist column inside albums too", "")),
        e("formats", "tracklist", "Biçim sütununu göster", "", [I + "ShowFormats"], en: ("Show the format column", "")),
        e("bitrate", "tracklist", "Bitrate sütununu göster", "", [I + "ShowBitrate"], en: ("Show the bitrate column", "")),
        e("waveforms", "tracklist", "Dalga formu sütununu göster", "", [I + "ShowWaveforms"], en: ("Show the waveform column", "")),
        e("durations", "tracklist", "Süre sütununu göster", "", [I + "ShowDurations"], en: ("Show the duration column", "")),
        e("technicalEverywhere", "tracklist", "Teknik sütunları tüm parça listelerinde göster", "", [I + "TechnicalColumnsEverywhere"], en: ("Show technical columns in every track list", "")),
        e("artistColumnWidth", "tracklist", "Sanatçı sütunu genişliği", "", [I + "ArtistColumnWidth"], en: ("Artist column width", "")),
        e("waveformMaximum", "tracklist", "Dalga formu en büyük genişliği", "", [I + "WaveformMaximum"], en: ("Largest waveform width", "")),
        e("showRightPanel", "rightPanel", "Sağ oynatıcı panelini göster", "", [I + "ShowRightPanel"], en: ("Show the right player panel", "")),
        e("panelWidth", "rightPanel", "Sağ panel genişliği", "Panelin kenarını sürükleyerek de değiştirebilirsin.", [P + "Width", I + "RightPanelWidth"],
          en: ("Right panel width", "You can also drag the panel's edge.")),
        e("panelTextScale", "rightPanel", "Sağ panel yazı ölçeği", "", [I + "PanelTextScale"], en: ("Right panel text scale", "")),
        e("nextTrack", "rightPanel", "Sağ panelde sıradaki parçayı göster", "", [I + "ShowNextTrack"], en: ("Show the next track in the right panel", "")),
        e("panelCover", "panel", "Albüm kapağı", "", [P + "ShowCover"], en: ("Album cover", "")),
        e("panelTitle", "panel", "Parça adı", "", [P + "ShowTitle"], en: ("Track title", "")),
        e("panelArtist", "panel", "Sanatçı adı", "", [P + "ShowArtist"], en: ("Artist name", "")),
        e("panelLyrics", "panel", "Şarkı sözleri", "Sağ paneldeki şarkı sözü kartı.", [P + "ShowLyrics"], en: ("Lyrics", "The lyrics card in the right panel.")),
        e("panelTechnical", "panel", "Teknik veriler düğmesi", "", [P + "ShowTechnicalButton"], en: ("Technical data button", "")),
        e("panelAudioOutput", "panel", "Ses çıkışı kontrolleri", "", [P + "ShowAudioOutput"], en: ("Audio output controls", "")),
        e("panelFields", "panel", "Bilgi alanları", "Seçimlerin tüm parçalar için saklanır. Dosyaların etiketleri değişmez.", [P + "HiddenFields"], below: true,
          en: ("Info fields", "Your choices apply to every track. The files' tags do not change.")),
        e("panelDefaults", "panel", "Sağ paneli sıfırla", "Sağ panelde görünenleri varsayılana döndürür.", en: ("Reset the right panel", "Returns what the right panel shows to the defaults.")),
        e("autoHideScrollbars", "scrolling", "Kaydırma çubuklarını otomatik gizle", "Kapalıyken arşiv ve istatistik sayfalarında kaydırma çubukları hep görünür.", [I + "AutoHideScrollbars"],
          en: ("Hide scroll bars automatically", "When off, scroll bars always show on library and statistics pages.")),
        // Oynatıcı
        e("playerHeight", "bottomPlayer", "Alt oynatıcı yüksekliği", "", [I + "PlayerHeight"], en: ("Bottom player height", "")),
        e("playerSideWidth", "bottomPlayer", "Oynatıcı yan kutu genişliği", "", [I + "PlayerSideWidth"], en: ("Player side box width", "")),
        e("playSize", "bottomPlayer", "Ana oynatma düğmesi boyutu", "", [I + "PlaySize"], en: ("Main play button size", "")),
        e("playRoundness", "bottomPlayer", "Ana oynatma düğmesi yuvarlaklığı", "", [I + "PlayRoundness"], en: ("Main play button roundness", "")),
        e("playerFrames", "bottomPlayer", "Oynatıcı kutularının zemin ve çerçevesini göster", "", [I + "PlayerFrames"], en: ("Show background and frame of player boxes", "")),
        e("showSignal", "bottomPlayer", "Sinyal yolu kutusunu göster", "", [I + "ShowSignal"], en: ("Show the signal path box", "")),
        e("showSeek", "bottomPlayer", "Akış çubuğunu göster", "", [I + "ShowSeek"], en: ("Show the seek bar", "")),
        e("showTimes", "bottomPlayer", "Süre göstergelerini göster", "", [I + "ShowTimes"], en: ("Show time indicators", "")),
        e("showVolume", "bottomPlayer", "Ses seviyesi kontrolünü göster", "", [I + "ShowVolume"], en: ("Show the volume control", "")),
        e("showShuffle", "bottomPlayer", "Karışık çalma düğmesini göster", "", [I + "ShowShuffle"], en: ("Show the shuffle button", "")),
        e("showRepeat", "bottomPlayer", "Tekrar düğmesini göster", "", [I + "ShowRepeat"], en: ("Show the repeat button", "")),
        e("signalHeading", "signal", "Başlığı göster", "Sinyal yolu kutusunun üstündeki “SİNYAL YOLU” başlığı.", [S + "ShowHeading"],
          en: ("Show the heading", "The “SIGNAL PATH” heading above the signal path box.")),
        e("signalLines", "signal", "Gösterilen bilgiler", "Kaynak biçimi, çıkış aygıtı, çıkış modu, ReplayGain, decoder, ses seviyesi ve teknik notlar. Kutuya sağ tıklayarak da seçebilirsin.",
          [S + "Hidden"], below: true, en: ("Information shown", "Source format, output device, output mode, ReplayGain, decoder, volume and technical notes. You can also right-click the box.")),
        e("showVisualizer", "visualizer", "Visualizer'ı göster", "", [I + "ShowVisualizer"], en: ("Show the visualizer", "")),
        e("visualizerMode", "visualizer", "Visualizer türü", "", ["visualizer.json:Mode", I + "VisualizerMode"], en: ("Visualizer type", "")),
        e("visualizerFps", "visualizer", "Visualizer kare hızı hedefi", "", [I + "VisualizerFps"], en: ("Visualizer frame rate target", "")),
        e("traceWidth", "visualizer", "Çizgi kalınlığı", "", [I + "TraceWidth"], en: ("Line width", "")),
        e("traceGlow", "visualizer", "Çizgi parıltısı", "", [I + "TraceGlow"], en: ("Line glow", "")),
        e("traceOpacity", "visualizer", "Visualizer görünürlüğü", "", [I + "TraceOpacity"], en: ("Visualizer visibility", "")),
        e("followLine", "lyrics", "Çalan satırı takip et", "Zamanlı sözlerde çalan satıra yumuşakça kaydırır. Kapalıyken çalan satır vurgulanır; sözleri kendin kaydırabilirsin.", [LY + "FollowCurrentLine"],
          en: ("Follow the current line", "Scrolls smoothly to the playing line of timed lyrics. When off, the line is highlighted and you scroll yourself.")),
        e("lyricsGlow", "lyrics", "Şarkı sözü kartının iç parıltısını göster", "", [I + "LyricsGlow"], en: ("Show the inner glow of the lyrics card", "")),
        e("fullscreenStyle", "fullscreen", "Tam ekran stili", "Klasik · denetimler boştayken gizlenir. Cam · denetimler cam görünümüyle ekranda kalır.", [I + "FullscreenStyle"],
          details: "Cam görünüm tam ekranın sağ üstündeki düğmeyle de açılıp kapanır. Saydamlığı azalt açıkken cam yerine opak kutular kullanılır; Kontrastı artır açıkken cam daha yoğun ve kenarları belirgin olur.",
          en: ("Fullscreen style", "Classic · controls hide when idle. Glass · controls stay on screen as glass."),
          enDetails: "The glass style can also be switched with the button at the top right of fullscreen. With Reduce Transparency on, opaque boxes are used instead of glass; with Increase Contrast on, the glass is denser and its edges are stronger."),
        e("fullscreenVisualizer", "fullscreen", "Tam ekranda kapak ve sözler yerine görselleştiriciyi göster", "Müziğe göre değişen sahneler; yalnızca görüntüdür, sese dokunmaz.", [I + "FullscreenVisualizer", I + "FullscreenVisualizerLyrics"],
          details: "Görselleştirici müziğe göre değişen sahneler çizer; sahneyi görüntüye tıklayarak veya ← → tuşlarıyla değiştirebilirsin. Yalnızca görüntüdür, sese dokunmaz. Şarkı sözleri düğmesi sözleri görselleştiricinin yanında buzlu bir panelde açar.",
          en: ("Show the visualizer instead of the cover and lyrics in fullscreen", "Scenes that follow the music; picture only, the sound is untouched."),
          enDetails: "The visualizer draws scenes that follow the music; change the scene by clicking the picture or with ← →. It is picture only and never touches the sound. The lyrics button opens the lyrics beside it on a frosted panel."),
        e("lyricsStatus", "lyrics", "Geçerli parçanın söz bilgisi", "Çalan parçanın sözlerinin nereden geldiği.", en: ("Lyrics of the current track", "Where the playing track's lyrics come from.")),
        // Ses
        e("automaticOutput", "output", "Otomatik uyumlu çıkış", "Açıkken macOS varsayılan çıkışı kullanılır ve aygıtın örnekleme hızı parçaya göre ayarlanır; parça bitince eski hıza dönülür.", [AU + "AutomaticOutput"],
          en: ("Automatic compatible output", "When on, the macOS default output is used and its sample rate follows the track; it returns afterwards.")),
        e("device", "output", "Ses çıkış aygıtı", "Seçim bir sonraki oynatmada uygulanır.", [AU + "DeviceId"], below: true, en: ("Audio output device", "The choice applies from the next playback.")),
        e("exclusive", "output", "Özel mod: aygıtın örnekleme hızını kaynağa eşle", "Bit-perfect çıkış için aygıt kaynağın hızına ayarlanır.", [AU + "Exclusive"],
          en: ("Exclusive mode: match the device's sample rate to the source", "For bit-perfect output the device is set to the source rate.")),
        e("hogMode", "output", "Hog Mode: aygıtı yalnızca Faemyr kullansın", "Hog Mode açıkken diğer uygulamalar bu aygıttan ses çalamaz. Faemyr durduğunda aygıt serbest bırakılır.", [AU + "MacHogMode"],
          en: ("Hog Mode: only Faemyr uses the device", "While on, other apps cannot play through this device. It is released when Faemyr stops.")),
        e("crossfade", "transitions", "Crossfade", "Parça kendiliğinden biterken sıradaki onunla karışarak başlar; karışma sırasında bit-perfect değildir.", ["playback-settings.json:CrossfadeSeconds"],
          en: ("Crossfade", "When a track ends on its own the next one starts mixed into it; not bit-perfect while mixing.")),
        e("replayGain", "volume", "ReplayGain", "Parça ya da albüm kazancına göre ses seviyesini eşitler. Değişiklikler bir sonraki parçada uygulanır.", [AU + "ReplayGain"],
          en: ("ReplayGain", "Evens out loudness by track or album gain. Changes apply from the next track.")),
        e("preamp", "volume", "Ön kazanç", "", [AU + "PreampDb"], en: ("Preamp", "")),
        e("preventClipping", "volume", "Tepeye göre kırpılmayı önle", "", [AU + "PreventClipping"], en: ("Prevent clipping using peaks", "")),
        e("pcmLimits", "pcm", "Aygıt başına en yüksek PCM hızı", "Yüksek hızları doğru çalamayan bir aygıt için sınır: kaynak daha yüksekse çıkış bu hıza indirilir (bit-perfect değildir).",
          [AU + "PcmRateLimits"], below: true,
          en: ("Highest PCM rate per device", "A cap for a device that cannot play high rates correctly: higher sources are converted down (not bit-perfect).")),
        // Ekolayzır
        e("eqEnabled", "parametric", "Ekolayzırı etkinleştir", "Ekolayzır ses örneklerini değiştirir; açıkken çıkış bit-perfect değildir. Kapalıyken ya da tüm bantlar düzken ses hiç işlenmez.", [EQ + "Enabled"],
          details: "Kırpılmayı önlemek için ön kazanç gerektiği kadar otomatik düşürülür; sıkıştırma veya limiter uygulanmaz. DSD/DoP çıkışında uygulanmaz. Değişiklikler çalarken hemen duyulur; Vazgeç önceki ayara döner.",
          en: ("Enable the equalizer", "The equalizer changes samples; while on, output is not bit-perfect. Off or flat, audio is not processed at all."),
          enDetails: "The preamp is lowered automatically as far as needed to avoid clipping; no compression or limiter. Not applied to DSD/DoP output. Changes are heard at once while playing; Cancel restores the previous setting."),
        e("eqPresets", "parametric", "Ön ayar", "Ön ayar seç, kaydet, sil ya da AutoEQ / Equalizer APO dosyası içe aktar.", [EQ + "PresetName", EQ + "Presets"], below: true,
          en: ("Preset", "Choose, save or delete a preset, or import an AutoEQ / Equalizer APO file.")),
        e("eqPreamp", "parametric", "Ön kazanç (dB) · −30 ile 0", "", [EQ + "PreampDb"], en: ("Preamp (dB) · −30 to 0", "")),
        e("eqBands", "parametric", "Bantlar", "Tür, frekans, kazanç ve Q; tepki eğrisi 48 kHz'de çizilir.", [EQ + "Bands"], below: true,
          en: ("Bands", "Type, frequency, gain and Q; the response curve is drawn at 48 kHz.")),
        e("crossfeed", "crossfeed", "Kulaklık crossfeed'i", "Kulaklıkta stereo sesi hoparlör dinlemeye yaklaştırır. Yalnızca stereo kaynaklarda uygulanır; açıkken çıkış bit-perfect değildir.", [EQ + "Crossfeed"],
          details: "Her kulağa diğer kanalın alçak frekansları az miktarda karıştırılır. Ekolayzırdan bağımsız açılır ve ondan sonra çalışır. Mono seviye korunur ve hiçbir frekans yükseltilmez. DSD/DoP çıkışında uygulanmaz.",
          en: ("Headphone crossfeed", "Brings stereo on headphones closer to listening on speakers. Stereo sources only; output is not bit-perfect while on."),
          enDetails: "A little of the other channel's low frequencies is mixed into each ear. It works independently of the equalizer and after it. Mono level is kept and no frequency is boosted. Not applied to DSD/DoP output."),
        // Müzik arşivi
        e("folders", "folders", "Müzik klasörleri", "Faemyr müzik dosyalarını yalnızca okur; etiketlerini veya klasörlerini değiştirmez.", below: true,
          en: ("Music folders", "Faemyr only reads music files; it never changes their tags or folders.")),
        e("scan", "folders", "Tarama", "Yeniden tara, tüm etiketleri yeniden oku ya da taramayı durdur. Klasör izleme açık: değişiklikler arşive otomatik yansır.",
          en: ("Scanning", "Rescan, reread all tags or stop the scan. Folder watching is on: changes reach the library automatically.")),
        e("formatsHelp", "folders", "Ek biçimler", "Ogg Vorbis, Opus, APE, WavPack ve DSD için FFmpeg gerekir; FLAC, ALAC, WAV, AIFF, MP3 ve AAC macOS ile yerel çalışır.",
          en: ("Extra formats", "Ogg Vorbis, Opus, APE, WavPack and DSD need FFmpeg; FLAC, ALAC, WAV, AIFF, MP3 and AAC play natively on macOS.")),
        e("dataFolder", "folders", "Veri klasörü", "Ayarlar, arşiv veritabanı, kapaklar ve yedekler burada.", en: ("Data folder", "Settings, the library database, covers and backups live here.")),
        e("appOnly", "tags", "Etiketleri yalnızca Faemyr'de değiştir", "Açıkken müzik dosyaların hiç değişmez; düzenlemeler Faemyr'in arşivinde tutulur.", ["tag-editing.json:AppOnly"],
          details: "Kapatırsan etiket düzenleyicideki “Müzik dosyalarına yaz” anahtarı kullanılabilir olur; dosyaya yazmayı yine her düzenlemede ayrıca seçmen gerekir. macOS sürümü şimdilik yalnızca FLAC dosyalarına yazar.",
          en: ("Change tags only in Faemyr", "When on, your music files never change; edits are kept in Faemyr's library."),
          enDetails: "If you turn it off, the tag editor's “Write to music files” switch becomes available; you still choose writing for each edit. The macOS version currently writes FLAC files only."),
        e("tagHistory", "tags", "Etiket geçmişi", "Yapılan etiket değişikliklerini gör ve geri al.", en: ("Tag history", "See and undo tag changes.")),
        e("photosEnabled", "artistPhotos", "Çevrimiçi sanatçı fotoğraflarını kullan", "Sanatçı fotoğrafları Wikipedia / Wikimedia Commons’tan, lisans ve kaynak bilgisiyle indirilir ve yerel olarak saklanır.", [AP + "Enabled"],
          en: ("Use online artist photos", "Artist photos are downloaded from Wikipedia / Wikimedia Commons with licence and source and kept locally.")),
        e("photosOnCards", "artistPhotos", "Sanatçı kartlarında fotoğraf göster", "Bir sanatçıya sağ tıklayarak yerel fotoğraf seçebilir veya albüm kapağına dönebilirsin.", [AP + "OnCards"],
          en: ("Show photos on artist cards", "Right-click an artist to choose a local photo or go back to the album cover.")),
        e("lyricsAutoSearch", "lyricsServices", "Sözü olmayan parçalar için internette bir kez otomatik ara", "Bulunamazsa o parça için yeniden otomatik aranmaz.", [LY + "AutoSearch"],
          details: "İnternette bul / Yeniden ara düğmesi parça bilgilerini LRCLIB’e, gerekirse sanatçı ve parça adını lyrics.ovh’ye gönderir. Müzik dosyası gönderilmez. Bulunan sözler çevrimdışı kullanım için yerel olarak saklanır.",
          en: ("Search online once for tracks without lyrics", "If nothing is found, that track is not searched again automatically."),
          enDetails: "Find online / Search again sends the track details to LRCLIB and, if needed, artist and title to lyrics.ovh. No music file is sent. Lyrics found are kept locally for offline use."),
        // Hesaplar
        e("scrobbleWhat", "scrobbling", "Ne gönderilir", "Yalnızca dinlediğin parçanın bilgileri; dosya adları ve klasörler gönderilmez. Bir hesap bağlamadığın sürece hiçbir şey gönderilmez.",
          details: "30 saniyeden uzun bir parçanın yarısı ya da 4 dakikası (hangisi önce gelirse) dinlendiğinde: sanatçı, parça adı, albüm, albüm sanatçısı, parça numarası, süre, dosyada varsa MusicBrainz kimlikleri ve dinlemenin başladığı zaman. İnternet yokken dinlemeler bu bilgisayarda sırada bekler.",
          en: ("What is sent", "Only details of the track you listened to; no file names or folders. Nothing is sent unless you connect an account."),
          enDetails: "When half of a track longer than 30 seconds, or 4 minutes, has been heard: artist, title, album, album artist, track number, duration, MusicBrainz IDs if present and the start time. Offline listens wait on this computer."),
        e("nowPlaying", "scrobbling", "Çalmaya başlayan parçayı “şu an dinleniyor” olarak da bildir", "Profilinde parça çalarken görünür; kalıcı bir kayıt oluşturmaz.", ["scrobble-settings.json:NowPlaying"],
          en: ("Also report the starting track as “now playing”", "Shows on your profile while playing; it creates no lasting record.")),
        e("scrobbleQueue", "scrobbling", "Bekleyen dinlemeler", "Sırada bekleyen dinlemeleri şimdi gönder.", en: ("Pending listens", "Send listens waiting in the queue now.")),
        e("lastfm", "lastfm", "Last.fm", "Bu macOS derlemesinde Last.fm API anahtarı yok; Last.fm'e gönderim Windows sürümünde kullanılabilir.",
          en: ("Last.fm", "This macOS build has no Last.fm API key; sending to Last.fm is available in the Windows version.")),
        e("listenbrainz", "listenbrainz", "ListenBrainz hesabı", "Token bu Mac'te Anahtar Zinciri'nde saklanır; dosyaya yazılmaz. Gönderilen dinlemeler herkese açıktır.", below: true,
          en: ("ListenBrainz account", "The token is kept in this Mac's Keychain, never in a file. Listens sent are public.")),
        // Bakım
        e("autoCheck", "updates", "Güncellemeleri günde bir kez denetle", "Yalnızca GitHub'daki Faemyr sürüm listesi okunur; senin, arşivinin ya da Mac'inin hiçbir bilgisi gönderilmez.", ["update-settings.json:AutoCheck"],
          en: ("Check for updates once a day", "Only Faemyr's release list on GitHub is read; nothing about you, your library or your Mac is sent.")),
        e("updateNow", "updates", "Sürüm ve güncelleme", "Şimdi kontrol et, indir ve SHA-256 ile doğrula ya da bu sürümü atla. Faemyr hiçbir şeyi kendiliğinden kurmaz.", below: true,
          en: ("Version and update", "Check now, download and verify with SHA-256, or skip this version. Faemyr never installs anything by itself.")),
        e("backupList", "backups", "Yedekler", "Her gün ve her sürüm değişikliğinde ayarlar, arşiv veritabanı, favoriler, listeler ve geçmiş yedeklenir. Önbellekler ve token yedeğe girmez.", below: true,
          en: ("Backups", "Settings, the library database, favourites, playlists and history are backed up daily and on every version change. Caches and the token are not included.")),
        e("diagnostics", "diagnostics", "Tanılama paketi", "Sorun bildirmek için ZIP: sürümler, ses aygıtları ve sinyal yolu, biçim istatistikleri, ayarlar (token'sız) ve hata günlüğü. Hiçbir yere yüklenmez.", below: true,
          en: ("Diagnostics package", "A ZIP for bug reports: versions, audio devices and signal path, format statistics, settings (no token) and the error log. Never uploaded.")),
        e("licences", "about", "Lisanslar", "Faemyr lisansı ve üçüncü taraf bildirimleri.", below: true, en: ("Licences", "Faemyr's licence and third-party notices.")),
    ]

    /// Keys in the settings files that are not settings on this Mac, with the reason. Everything else must have a row.
    public static let notSettings: [String: String] = [
        I + "ColumnOrder": "Windows column drag order; macOS has no column reordering and keeps it untouched",
        I + "AlbumButtonHeight": "Windows-only album button; preserved",
        I + "ScrollbarWidth": "macOS draws its own scroll bars; preserved for Windows",
        I + "ScrollbarDelay": "macOS draws its own scroll bars; preserved for Windows",
        AU + "DopEnabled": "the macOS port has no DoP output yet; preserved for Windows",
        AU + "DopDevices": "the macOS port has no DoP output yet; preserved for Windows",
        "playback-settings.json:Gapless": "the macOS engine is always gapless; preserved for Windows",
        AP + "AlbumCoverArtists": "per-artist choice made from the artist's context menu",
        PL + "Volume": "player state, set with the volume control", PL + "Muted": "player state, set with the mute button",
        "update-settings.json:LastCheck": "state written by the update check", "update-settings.json:Latest": "state written by the update check",
        "update-settings.json:Skipped": "set by “Bu sürümü atla” in the update row",
        "scrobble-settings.json:ListenBrainzUser": "account state, set by connecting", "scrobble-settings.json:ListenBrainzToken": "Windows-only encrypted token; the Mac uses the Keychain",
        "scrobble-settings.json:ListenBrainzReconnect": "account state", "scrobble-settings.json:LastFmUser": "Windows-only Last.fm account; preserved",
        "scrobble-settings.json:LastFmSession": "Windows-only Last.fm account; preserved", "scrobble-settings.json:LastFmReconnect": "Windows-only Last.fm account; preserved",
        "album-sort.json:Mode": "sort order chosen on the Albums page", "album-sort.json:ArtistMode": "sort order chosen on the Artists page",
        "album-sort.json:GroupByLetter": "chosen in the Albums page's sort menu",
    ]

    public static func category(_ id: String) -> SettingsCategory? { categories.first { $0.id == id } }
    public static func group(_ id: String) -> SettingsGroupInfo? { groups.first { $0.id == id } }
    public static func groups(in category: String) -> [SettingsGroupInfo] { groups.filter { $0.category == category } }
    public static func entries(in group: String) -> [SettingsEntry] { entries.filter { $0.group == group } }
    public static func categoryOf(_ entry: SettingsEntry) -> String { group(entry.group)?.category ?? "" }

    /// Every word of the query must appear in the entry or its group title, in Turkish or English.
    public static func matches(_ entry: SettingsEntry, _ query: String) -> Bool {
        let words = query.split(whereSeparator: \.isWhitespace).map(String.init)
        guard !words.isEmpty else { return true }
        let groupTitle = group(entry.group).map { $0.title + "\n" + L.inEnglish($0.title) } ?? ""
        let text = entry.searchText + "\n" + groupTitle
        return words.allSatisfy { SearchText.contains(text, $0) || text.range(of: $0, options: [.caseInsensitive, .diacriticInsensitive]) != nil }
    }
    public static func search(_ query: String) -> [SettingsEntry] { entries.filter { matches($0, query) } }

    /// Opens an older section name or a category id: (category, group to scroll to).
    public static func resolve(_ section: String) -> (category: String, group: String) {
        if let a = aliases[section] { return a }
        return categories.contains { $0.id == section } ? (section, "") : ("general", "")
    }
}
