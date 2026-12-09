import SwiftUI
import AppKit
import FaemyrCore

// Settings window (SettingsWindow.cs / SettingsKit.cs, v0.10.55): categories with icons and a search box on the
// left; on the right the category's groups, each a rounded card of rows (name and summary on the left, the control
// on the right or under it), and a closed "Gelişmiş" part for rarely needed groups. The structure comes from
// SettingsCatalog; SettingControls draws each row's control by its id.

struct SettingsView: View {
    @Environment(AppModel.self) var model
    @Environment(EqualizerDraft.self) var draft
    let close: (Bool) -> Void
    /// Development aids for snapshots: start with a search, or jump to a row as search would.
    var initialQuery = ""
    var initialJump = ""
    var initialAdvanced = false
    @Local private var category = "general"
    @Local private var query = ""
    @Local private var highlighted: String?
    @Local private var advancedOpen: Set<String> = []
    @Local private var scrollTarget: String?
    @FocusState private var searchFocused: Bool

    var searching: Bool { !query.trimmingCharacters(in: .whitespaces).isEmpty }

    var body: some View {
        let theme = model.theme
        HStack(alignment: .top, spacing: 14) {
            navigation(theme).frame(width: 248)
            VStack(spacing: 0) {
                ScrollViewReader { proxy in
                    ScrollView {
                        VStack(alignment: .leading, spacing: 0) {
                            Color.clear.frame(height: 0).id("top")
                            if searching { searchResults(theme) } else { page(theme) }
                        }
                        .frame(maxWidth: 860, alignment: .leading)
                        .padding(.horizontal, 22).padding(.top, 18).padding(.bottom, 10)
                        .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    .onChange(of: scrollTarget) {
                        guard let t = scrollTarget else { return }
                        withAnimation(.easeOut(duration: 0.2)) { proxy.scrollTo(t, anchor: .top) }
                        scrollTarget = nil
                    }
                }
                footer(theme)
            }
        }
        .padding(14)
        .background(theme.canvas)
        .foregroundStyle(theme.ink)
        .environment(\.theme, theme)
        .background(Button("") { searchFocused = true }.keyboardShortcut("f", modifiers: .command).opacity(0).accessibilityHidden(true))
        .onAppear {
            open(model.settingsSection)
            if initialAdvanced { advancedOpen.insert(model.settingsSection) }
            if !initialQuery.isEmpty { query = initialQuery }
            if let e = SettingsCatalog.entries.first(where: { $0.id == initialJump }) { jump(e) }
        }
        .onChange(of: model.settingsSection) { open(model.settingsSection) }
        .onChange(of: model.settingsJump) { open(model.settingsSection) }
    }

    // MARK: Navigation

    func navigation(_ theme: Theme) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(tr("Ayarlar")).font(.system(size: 24, weight: .bold)).padding(.leading, 6).padding(.bottom, 16)
                .accessibilityAddTraits(.isHeader)
            HStack(spacing: 8) {
                Icon(name: "search", size: 16, color: theme.muted)
                TextField("", text: $query, prompt: Text(tr("Ayarlarda ara")).foregroundStyle(theme.muted.opacity(0.75)))
                    .textFieldStyle(.plain).font(theme.font(13)).focused($searchFocused)
                    .onSubmit { if let first = SettingsCatalog.search(query).first { jump(first) } }
                    .onExitCommand { query = "" }
                    .accessibilityLabel(tr("Ayarlarda ara"))
                if !query.isEmpty {
                    Button { query = "" } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(theme.muted) }.buttonStyle(.plain).help(tr("Aramayı temizle"))
                }
            }
            .padding(.horizontal, 10).frame(height: 36)
            .background(RoundedRectangle(cornerRadius: theme.buttonRadius).fill(theme.control))
            .overlay(RoundedRectangle(cornerRadius: theme.buttonRadius).strokeBorder(searchFocused ? theme.accent : theme.line, lineWidth: 1))
            .help(tr("Ayarlarda ara") + " · ⌘F")
            .padding(.bottom, 14)
            ScrollView {
                VStack(spacing: 6) {
                    ForEach(SettingsCatalog.categories) { c in
                        let active = !searching && category == c.id
                        Button { query = ""; select(c.id) } label: {
                            HStack(spacing: 10) {
                                Icon(name: c.icon, size: 18, color: active ? theme.onAccent : theme.ink)
                                Text(tr(c.title)).lineLimit(1)
                                Spacer(minLength: 0)
                            }
                            .frame(height: 24)
                        }
                        .buttonStyle(FButtonStyle(background: active ? theme.accent : theme.c("NavigationSurface"), foreground: active ? theme.onAccent : theme.ink))
                        .help(tr(c.summary))
                        .accessibilityLabel(tr(c.title)).accessibilityHint(tr(c.summary))
                        .accessibilityAddTraits(active ? .isSelected : [])
                    }
                }
            }
            .scrollIndicators(.never)
        }
        .padding(EdgeInsets(top: 18, leading: 14, bottom: 14, trailing: 14))
        .background(RoundedRectangle(cornerRadius: theme.cardRadius).fill(theme.surface))
    }

    // MARK: Pages

    func page(_ theme: Theme) -> some View {
        let c = SettingsCatalog.category(category) ?? SettingsCatalog.categories[0]
        let groups = SettingsCatalog.groups(in: c.id)
        let advanced = groups.filter(\.advanced)
        let open = advancedOpen.contains(c.id)
        return VStack(alignment: .leading, spacing: 0) {
            Text(tr(c.title)).font(.system(size: 26, weight: .bold)).accessibilityAddTraits(.isHeader)
            Text(tr(c.summary)).font(.system(size: 13)).foregroundStyle(theme.muted).padding(.top, 4).padding(.bottom, 22)
            ForEach(groups.filter { !$0.advanced }) { g in
                SettingsGroupCard(group: g, entries: SettingsCatalog.entries(in: g.id), highlighted: highlighted).id("group-" + g.id)
            }
            if !advanced.isEmpty {
                Button { if open { advancedOpen.remove(c.id) } else { advancedOpen.insert(c.id) } } label: {
                    HStack {
                        VStack(alignment: .leading, spacing: 3) {
                            Text(tr("Gelişmiş")).font(.system(size: 14))
                            Text(advanced.map { tr($0.title) }.joined(separator: ", ")).font(.system(size: 12)).foregroundStyle(theme.muted)
                        }
                        Spacer()
                        Image(systemName: open ? "chevron.up" : "chevron.down").foregroundStyle(theme.muted)
                    }
                    .padding(.horizontal, 18).padding(.vertical, 14).contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .background(RoundedRectangle(cornerRadius: theme.cardRadius).fill(theme.surface))
                .overlay(RoundedRectangle(cornerRadius: theme.cardRadius).strokeBorder(theme.line, lineWidth: 1))
                .accessibilityLabel(tr("Gelişmiş") + ": " + advanced.map { tr($0.title) }.joined(separator: ", "))
                .accessibilityValue(tr(open ? "açık" : "kapalı"))
                .padding(.bottom, 20)
                if open {
                    ForEach(advanced) { g in
                        SettingsGroupCard(group: g, entries: SettingsCatalog.entries(in: g.id), highlighted: highlighted).id("group-" + g.id)
                    }
                }
            }
        }
    }

    /// Every matching row from all categories at once, under its category and group; a row's name jumps to it.
    func searchResults(_ theme: Theme) -> some View {
        let found = SettingsCatalog.search(query)
        return VStack(alignment: .leading, spacing: 0) {
            if found.isEmpty {
                Text(trn("“{0}” için ayar bulunamadı.", query.trimmingCharacters(in: .whitespaces))).font(.system(size: 14)).foregroundStyle(theme.muted).padding(.top, 8)
            }
            ForEach(SettingsCatalog.categories) { c in
                let groups = SettingsCatalog.groups(in: c.id).filter { g in found.contains { $0.group == g.id } }
                if !groups.isEmpty {
                    Text(tr(c.title)).font(.system(size: 20, weight: .bold)).padding(.bottom, 12).accessibilityAddTraits(.isHeader)
                    ForEach(groups) { g in
                        SettingsGroupCard(group: g, entries: found.filter { $0.group == g.id }, highlighted: nil, jump: { jump($0) })
                    }
                }
            }
        }
    }

    func footer(_ theme: Theme) -> some View {
        HStack(spacing: 16) {
            Text(tr("Değişiklikler hemen önizlenir; Kaydet ile kalıcı olur. Klasör, hesap ve bakım işlemleri hemen uygulanır."))
                .font(.system(size: 12)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true)
            Spacer()
            Button(tr("Vazgeç")) { close(false) }.buttonStyle(FButtonStyle()).keyboardShortcut(.cancelAction)
            Button(tr("Kaydet")) { close(true) }.buttonStyle(FButtonStyle(background: theme.accent, foreground: theme.onAccent)).keyboardShortcut(.defaultAction)
        }
        .padding(EdgeInsets(top: 12, leading: 22, bottom: 4, trailing: 22))
    }

    // MARK: Moving around

    func open(_ section: String) {
        let target = SettingsCatalog.resolve(section)
        query = ""
        select(target.category, group: target.group)
    }

    func select(_ id: String, group: String = "") {
        category = id
        if let g = SettingsCatalog.group(group), g.advanced { advancedOpen.insert(id) }
        DispatchQueue.main.async { scrollTarget = group.isEmpty ? "top" : "group-" + group }
    }

    /// From search: leave search, open the row's category (and its Advanced part), scroll to it and flash it.
    func jump(_ e: SettingsEntry) {
        let c = SettingsCatalog.categoryOf(e)
        query = ""
        category = c
        if SettingsCatalog.group(e.group)?.advanced == true { advancedOpen.insert(c) }
        highlighted = e.id
        // Scroll once the new page is in place, and again after its rows have their final heights.
        for delay in [0.05, 0.35] { DispatchQueue.main.asyncAfter(deadline: .now() + delay) { if highlighted == e.id { scrollTarget = "row-" + e.id } } }
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.8) { if highlighted == e.id { withAnimation(.easeOut(duration: 0.4)) { highlighted = nil } } }
    }
}

// MARK: - Cards and rows

struct SettingsGroupCard: View {
    @Environment(\.theme) var theme
    let group: SettingsGroupInfo
    let entries: [SettingsEntry]
    let highlighted: String?
    var jump: ((SettingsEntry) -> Void)? = nil
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(tr(group.title)).font(.system(size: 13, weight: .semibold)).foregroundStyle(theme.muted).padding(.leading, 6)
                .accessibilityAddTraits(.isHeader)
            VStack(spacing: 0) {
                ForEach(Array(entries.enumerated()), id: \.element.id) { i, e in
                    if i > 0 { Rectangle().fill(theme.line).frame(height: 1) }
                    SettingRowView(entry: e, highlighted: highlighted == e.id, jump: jump).id("row-" + e.id)
                }
            }
            .padding(.horizontal, 18)
            .background(RoundedRectangle(cornerRadius: theme.cardRadius).fill(theme.surface))
            .overlay(RoundedRectangle(cornerRadius: theme.cardRadius).strokeBorder(theme.line, lineWidth: 1))
        }
        .padding(.bottom, 20)
    }
}

struct SettingRowView: View {
    @Environment(AppModel.self) var model
    @Environment(EqualizerDraft.self) var draft
    @Environment(\.theme) var theme
    let entry: SettingsEntry
    let highlighted: Bool
    var jump: ((SettingsEntry) -> Void)?
    @Local private var detailsOpen = false

    var body: some View {
        let control = SettingControls(model: model, draft: draft).make(entry.id)
        VStack(alignment: .leading, spacing: 0) {
            if entry.below {
                VStack(alignment: .leading, spacing: 0) {
                    text
                    if let control { control.padding(.top, 12) }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            } else {
                HStack(alignment: .center, spacing: 20) {
                    text.frame(maxWidth: .infinity, alignment: .leading)
                    if let control { control }
                }
            }
            if detailsOpen {
                Text(entry.displayDetails).font(.system(size: 12)).foregroundStyle(theme.muted).lineSpacing(4)
                    .fixedSize(horizontal: false, vertical: true).padding(.top, 8).padding(.bottom, 2)
            }
        }
        .padding(.vertical, 14)
        .background(
            RoundedRectangle(cornerRadius: 8).strokeBorder(theme.accent, lineWidth: 2).padding(.horizontal, -10).padding(.vertical, 4)
                .opacity(highlighted ? 1 : 0)
        )
        .accessibilityElement(children: .contain)
    }

    var text: some View {
        VStack(alignment: .leading, spacing: 3) {
            if let jump {
                Button { jump(entry) } label: { Text(entry.displayTitle).font(.system(size: 14)).foregroundStyle(theme.accent).multilineTextAlignment(.leading) }
                    .buttonStyle(.plain).help(tr("Bu ayara git")).accessibilityHint(tr("Bu ayara git"))
            } else {
                Text(entry.displayTitle).font(.system(size: 14)).fixedSize(horizontal: false, vertical: true)
            }
            if !entry.displaySummary.isEmpty {
                Text(entry.displaySummary).font(.system(size: 12)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true)
            }
            if !entry.details.isEmpty {
                Button(tr(detailsOpen ? "Ayrıntıları gizle" : "Ayrıntılar")) { detailsOpen.toggle() }
                    .buttonStyle(.plain).font(.system(size: 12)).foregroundStyle(theme.accent).padding(.top, 2)
                    .accessibilityHint(entry.displayTitle)
            }
        }
    }
}

// MARK: - Small controls

/// The switch alone (the row shows the name).
struct RowSwitch: View {
    @Environment(\.theme) var theme
    @Binding var isOn: Bool
    var label = ""
    var body: some View {
        Button { withAnimation(.easeOut(duration: 0.15)) { isOn.toggle() } } label: {
            ZStack(alignment: isOn ? .trailing : .leading) {
                Capsule().fill(isOn ? theme.accent : theme.control).overlay(Capsule().strokeBorder(isOn ? theme.accent : theme.line, lineWidth: 1))
                Circle().fill(isOn ? theme.onAccent : theme.muted).frame(width: 16, height: 16).padding(.horizontal, 3)
            }
            .frame(width: 44, height: 24).contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(label).accessibilityValue(tr(isOn ? "açık" : "kapalı")).accessibilityAddTraits(.isToggle)
    }
}

/// A slider with its value at the right (SettingsKit.SliderBox).
struct RowSlider: View {
    @Environment(\.theme) var theme
    @Binding var value: Double
    let range: ClosedRange<Double>
    var step: Double = 1
    var unit = ""
    var body: some View {
        HStack(spacing: 10) {
            SeekBar(value: value - range.lowerBound, maximum: range.upperBound - range.lowerBound, onChange: { set($0) }, onCommit: { set($0) }, thumbAlways: true)
            Text((step < 1 ? String(format: "%.1f", value) : "\(Int(value.rounded()))") + unit).font(.system(size: 12)).foregroundStyle(theme.muted)
                .frame(minWidth: 56, alignment: .trailing)
        }
        .frame(width: 260)
        .accessibilityElement().accessibilityValue((step < 1 ? String(format: "%.1f", value) : "\(Int(value.rounded()))") + unit)
        .accessibilityAdjustableAction { d in set(value - range.lowerBound + (d == .increment ? step : -step)) }
    }
    func set(_ raw: Double) { value = (((raw + range.lowerBound) / step).rounded() * step).clamped(range.lowerBound, range.upperBound) }
}

extension Binding where Value == Int {
    var double: Binding<Double> { Binding<Double>(get: { Double(wrappedValue) }, set: { wrappedValue = Int($0.rounded()) }) }
}

struct ColorRoleEditor: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var role = "Accent"
    @Local private var hex = ""
    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 16) {
                Icon(name: "play", size: 20, color: theme.onAccent).frame(width: 44, height: 44).background(Circle().fill(theme.accent))
                VStack(alignment: .leading, spacing: 3) {
                    Text(tr("Çalan parça")).font(.system(size: 16, weight: .semibold)).foregroundStyle(theme.playing)
                    Text(tr("Oynatma düğmesi ve çalan parça vurgusu")).font(.system(size: 12)).foregroundStyle(theme.muted)
                }
            }
            FPicker(items: colorRoles.map(\.key), label: { k in tr(colorRoles.first { $0.key == k }!.name) }, selection: $role).frame(width: 300)
            HStack(spacing: 10) {
                ForEach(["#C8F281", "#F4F4F4", "#5CB8FF", "#A99CFF", "#F28FC1", "#FF9B6A", "#E9C25F", "#4FD1B2", "#4A7BE0", "#D9475B"], id: \.self) { c in
                    Button { apply(c) } label: { RoundedRectangle(cornerRadius: 8).fill(Color(hex: c)).frame(width: 30, height: 30).overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(theme.line)) }
                        .buttonStyle(.plain).accessibilityLabel(c)
                }
            }
            HStack(spacing: 12) {
                RoundedRectangle(cornerRadius: 8).fill(Color(model.palette[role])).frame(width: 36, height: 36).overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(theme.line))
                FTextField(placeholder: "#RRGGBB", text: $hex).frame(width: 140).onSubmit { apply(hex) }
                ColorPicker("", selection: Binding(get: { Color(model.palette[role]) }, set: { c in
                    if let n = NSColor(c).usingColorSpace(.sRGB) { apply(String(format: "#%02X%02X%02X", Int(n.redComponent * 255), Int(n.greenComponent * 255), Int(n.blueComponent * 255))) }
                }), supportsOpacity: false).labelsHidden()
                Button(tr("Varsayılan renk")) { reset(role) }.buttonStyle(FButtonStyle())
            }
        }
        .onAppear { hex = model.palette[role].hex }
        .onChange(of: role) { hex = model.palette[role].hex }
    }
    func apply(_ value: String) {
        guard let h = AppearancePreferences.normalizeHex(value) else { return }
        switch role { case "Accent": model.appearance.accent = h; case "PlayingAccent": model.appearance.playingColor = h; default: model.appearance.colors[role] = h }
        model.applyAppearance(); hex = h
    }
    func reset(_ key: String) {
        switch key { case "Accent": model.appearance.accent = nil; case "PlayingAccent": model.appearance.playingColor = nil; default: model.appearance.colors[key] = nil }
        model.applyAppearance(); hex = model.palette[key].hex
    }
}

struct CheckList: View {
    @Environment(\.theme) var theme
    let items: [(String, String)]
    let isOn: (String) -> Bool
    let set: (String, Bool) -> Void
    var body: some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: 220), alignment: .leading)], alignment: .leading, spacing: 8) {
            ForEach(items, id: \.0) { key, title in
                Toggle(tr(title), isOn: Binding(get: { isOn(key) }, set: { set(key, $0) })).toggleStyle(FCheckboxStyle()).font(.system(size: 13))
            }
        }
    }
}

struct PanelFieldsControl: View {
    @Environment(AppModel.self) var model
    @Local private var query = ""
    var body: some View {
        let core = ["Dosya", "Sanatçı", "Albüm", "Biçim", "Ortalama bitrate", "Süre"]
        var seen = Set<String>()
        let keys = (core + model.library.prefix(3000).flatMap { $0.fields.map(\.key) } + model.panel.hiddenFields).filter { seen.insert($0.lowercased()).inserted }
            .sorted { a, b in let ca = core.contains(a), cb = core.contains(b); return ca != cb ? ca : a.ciCompare(b) == .orderedAscending }
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 8) {
                FTextField(placeholder: tr("Bilgi alanı ara"), text: $query).frame(width: 240)
                Button(tr("Tümünü göster")) { model.panel.hiddenFields = [] }.buttonStyle(FButtonStyle(padding: EdgeInsets(top: 7, leading: 12, bottom: 7, trailing: 12)))
                Button(tr("Tümünü gizle")) { model.panel.hiddenFields = keys }.buttonStyle(FButtonStyle(padding: EdgeInsets(top: 7, leading: 12, bottom: 7, trailing: 12)))
            }
            ScrollView {
                CheckList(items: keys.filter { query.isEmpty || tr($0).ciContains(query) }.map { ($0, $0) }, isOn: { model.panel.isVisible($0) }, set: { key, on in
                    model.panel.hiddenFields.removeAll { $0.caseInsensitiveCompare(key) == .orderedSame }; if !on { model.panel.hiddenFields.append(key) }
                })
            }
            .frame(maxHeight: 220)
        }
    }
}

struct PcmLimitsControl: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if model.devices.isEmpty { Text(tr("Ses çıkış aygıtı bulunamadı.")).font(.system(size: 12)).foregroundStyle(theme.muted) }
            ForEach(model.devices, id: \.uid) { d in
                HStack {
                    Text(d.name).font(.system(size: 13)).lineLimit(1)
                    Spacer()
                    FPicker(items: [0, 48000, 96000], label: { $0 == 0 ? tr("Sınır yok") : trf("en çok {} kHz", $0 / 1000) },
                            selection: Binding(get: { model.audioPrefs.pcmRateLimits[d.uid] ?? 0 }, set: { model.audioPrefs.pcmRateLimits[d.uid] = $0 == 0 ? nil : $0 }), height: 34)
                        .frame(width: 200)
                }
            }
        }
    }
}

// MARK: - Controls by row id

@MainActor struct SettingControls {
    let model: AppModel
    let draft: EqualizerDraft

    func sw(_ b: Binding<Bool>, _ label: String) -> AnyView { AnyView(RowSwitch(isOn: b, label: label)) }
    func sl(_ b: Binding<Double>, _ r: ClosedRange<Double>, step: Double = 1, unit: String = "") -> AnyView { AnyView(RowSlider(value: b, range: r, step: step, unit: unit)) }
    func button(_ title: String, accent: Bool = false, _ action: @escaping () -> Void) -> AnyView {
        AnyView(Button(tr(title), action: action).buttonStyle(FButtonStyle(background: accent ? model.theme.accent : nil, foreground: accent ? model.theme.onAccent : nil)))
    }
    func picker<T: Hashable>(_ items: [T], _ label: @escaping (T) -> String, _ b: Binding<T>, width: CGFloat = 240) -> AnyView {
        AnyView(FPicker(items: items, label: label, selection: b, height: 36).frame(width: width))
    }
    /// Live appearance values need a palette rebuild.
    func look<T>(_ key: WritableKeyPath<AppearancePreferences, T>) -> Binding<T> {
        Binding(get: { model.appearance[keyPath: key] }, set: { model.appearance[keyPath: key] = $0; model.applyAppearance() })
    }
    func refreshing(_ b: Binding<Int>) -> Binding<Double> {
        Binding(get: { Double(b.wrappedValue) }, set: { b.wrappedValue = Int($0.rounded()); model.refresh() })
    }

    func make(_ id: String) -> AnyView? {
        let m = Bindable(model)
        let ui = m.ui
        let label = SettingsCatalog.entries.first { $0.id == id }?.displayTitle ?? id
        switch id {
        // Genel
        case "language": return picker(["tr", "en"], { $0 == "en" ? "English" : "Türkçe" }, Binding(get: { L.readLanguage() }, set: { L.save($0) }), width: 200)
        case "autoPlay": return sw(m.playerPrefs.autoPlayOnStartup, label)
        case "miniPlayer": return button("Mini oynatıcıyı aç") { MiniPlayerController.shared.toggle(model) }
        case "mediaKeys", "shortcuts": return AnyView(EmptyView())
        // Görünüm
        case "theme": return picker(Themes.choices.map(\.id), { id in Themes.choices.first { $0.id == id }?.name ?? id }, Binding(get: { model.themeId }, set: { model.themeId = $0; model.applyAppearance() }))
        case "moduleTransparency": return sw(look(\.moduleTransparency), label)
        case "colorRoles": return AnyView(ColorRoleEditor())
        case "listOpacity": return sl(look(\.listOpacity), 0...100, unit: "%")
        case "listBlur": return sl(look(\.blurRadius), 0...60)
        case "resetColors": return button("Tümünü sıfırla") { model.appearance = AppearancePreferences(); model.applyAppearance() }
        case "artworkBackground": return sw(ui.albumArtworkBackground, label)
        case "artworkOpacity": return sl(ui.artworkOpacity, 0...70, unit: "%")
        case "artworkBlur": return sl(ui.artworkBlur, 0...120)
        case "font":
            let fonts = ["Segoe UI"] + NSFontManager.shared.availableFontFamilies
            return picker(fonts, { $0 == "Segoe UI" ? "System (SF Pro)" : $0 }, ui.fontFamily)
        case "fontScale": return sl(ui.fontScale, 85...125, unit: "%")
        case "pageTitle": return sl(ui.pageTitleSize, 24...44)
        case "albumTitle": return sl(ui.albumTitleSize, 30...72)
        case "lyricsSize": return sl(ui.lyricsFontSize, 13...28)
        case "resetTypography": return button("Yazıları sıfırla") {
            let p = InterfacePreferences(); model.ui.fontFamily = p.fontFamily; model.ui.fontScale = p.fontScale; model.ui.pageTitleSize = p.pageTitleSize
            model.ui.albumTitleSize = p.albumTitleSize; model.ui.lyricsFontSize = p.lyricsFontSize
        }
        // Düzen
        case "sidebarWidth": return sl(ui.sidebarWidth, 180...260)
        case "navigationHeight": return sl(ui.navigationHeight, 36...56)
        case "navigationGap": return sl(ui.navigationGap, 4...14)
        case "navigationItems":
            return AnyView(CheckList(items: [("albums", "Albümler"), ("artists", "Sanatçılar"), ("tracks", "Tüm parçalar"), ("favorites", "Favoriler"), ("playlists", "Çalma listeleri"), ("queue", "Çalma kuyruğu")],
                                     isOn: { !model.ui.hiddenNavigation.contains($0) }, set: { key, on in model.ui.hiddenNavigation.removeAll { $0 == key }; if !on { model.ui.hiddenNavigation.append(key) } }))
        case "contentPadding": return sl(ui.contentPadding, 16...42)
        case "albumColumns": return sl(refreshing(ui.albumColumns), 3...8)
        case "artistColumns": return sl(refreshing(ui.artistColumns), 3...8)
        case "playlistColumns": return sl(refreshing(ui.playlistColumns), 2...6)
        case "cardGap": return sl(ui.cardGap, 2...20)
        case "libraryStats": return sw(ui.showLibraryStats, label)
        case "resetLayout": return button("Düzeni sıfırla") {
            let p = InterfacePreferences(); model.ui.sidebarWidth = p.sidebarWidth; model.ui.navigationHeight = p.navigationHeight; model.ui.navigationGap = p.navigationGap
            model.ui.contentPadding = p.contentPadding; model.ui.albumColumns = p.albumColumns; model.ui.artistColumns = p.artistColumns; model.ui.playlistColumns = p.playlistColumns
            model.ui.cardGap = p.cardGap; model.ui.cardRadius = p.cardRadius; model.ui.buttonRadius = p.buttonRadius; model.ui.panelRadius = p.panelRadius
            model.ui.coverMaximum = p.coverMaximum; model.ui.hiddenNavigation = []; model.refresh()
        }
        case "cardRadius": return sl(ui.cardRadius, 0...32)
        case "buttonRadius": return sl(ui.buttonRadius, 0...24)
        case "panelRadius": return sl(ui.panelRadius, 0...32)
        case "coverMaximum": return sl(ui.coverMaximum, 220...360)
        case "cardDetails": return sw(ui.showCardDetails, label)
        case "circularArtists": return sw(ui.circularArtists, label)
        case "albumQuality": return sw(ui.showAlbumQuality, label)
        case "albumActionHeight": return sl(ui.albumActionHeight, 34...52)
        case "rowHeight": return sl(ui.rowHeight, 38...82)
        case "alternatingRows": return sw(ui.alternatingRows, label)
        case "trackFavorites": return sw(ui.showTrackFavorites, label)
        case "trackNumbers": return sw(ui.showTrackNumbers, label)
        case "ratings": return sw(ui.showRatings, label)
        case "artists": return sw(ui.showArtists, label)
        case "artistsInAlbums": return sw(ui.artistsInAlbums, label)
        case "formats": return sw(ui.showFormats, label)
        case "bitrate": return sw(ui.showBitrate, label)
        case "waveforms": return sw(ui.showWaveforms, label)
        case "durations": return sw(ui.showDurations, label)
        case "technicalEverywhere": return sw(ui.technicalColumnsEverywhere, label)
        case "artistColumnWidth": return sl(ui.artistColumnWidth, 100...260)
        case "waveformMaximum": return sl(ui.waveformMaximum, 100...260)
        case "showRightPanel": return sw(ui.showRightPanel, label)
        case "panelWidth": return sl(m.panel.width, 280...640)
        case "panelTextScale": return sl(ui.panelTextScale, 85...135, unit: "%")
        case "nextTrack": return sw(ui.showNextTrack, label)
        case "panelCover": return sw(m.panel.showCover, label)
        case "panelTitle": return sw(m.panel.showTitle, label)
        case "panelArtist": return sw(m.panel.showArtist, label)
        case "panelLyrics": return sw(m.panel.showLyrics, label)
        case "panelTechnical": return sw(m.panel.showTechnicalButton, label)
        case "panelAudioOutput": return sw(m.panel.showAudioOutput, label)
        case "panelFields": return AnyView(PanelFieldsControl())
        case "panelDefaults": return button("Varsayılanlar") { model.panel = PanelPreferences() }
        case "autoHideScrollbars": return sw(ui.autoHideScrollbars, label)
        // Oynatıcı
        case "playerHeight": return sl(ui.playerHeight, 110...200)
        case "playerSideWidth": return sl(ui.playerSideWidth, 260...340)
        case "playSize": return sl(ui.playSize, 40...64)
        case "playRoundness": return sl(ui.playRoundness, 0...100, unit: "%")
        case "playerFrames": return sw(ui.playerFrames, label)
        case "fullscreenStyle": return picker(["classic", "glass"], { tr($0 == "glass" ? "Cam · denetimler cam görünümüyle ekranda kalır" : "Klasik · denetimler boştayken gizlenir") }, ui.fullscreenStyle, width: 380)
        case "fullscreenVisualizer": return sw(ui.fullscreenVisualizer, label)
        case "showSignal": return sw(ui.showSignal, label)
        case "showSeek": return sw(ui.showSeek, label)
        case "showTimes": return sw(ui.showTimes, label)
        case "showVolume": return sw(ui.showVolume, label)
        case "showShuffle": return sw(ui.showShuffle, label)
        case "showRepeat": return sw(ui.showRepeat, label)
        case "signalHeading": return sw(Binding(get: { model.signalDisplay.showHeading }, set: { model.signalDisplay.showHeading = $0; saveSignal() }), label)
        case "signalLines":
            return AnyView(CheckList(items: SignalDisplayPreferences.choices.map { ($0.0, $0.1 == "Çıkış modu ve Windows biçimi" ? "Çıkış modu ve macOS biçimi" : $0.1) },
                                     isOn: { model.signalDisplay.shows($0) },
                                     set: { key, on in model.signalDisplay.hidden.removeAll { $0 == key }; if !on { model.signalDisplay.hidden.append(key) }; saveSignal() }))
        case "showVisualizer": return sw(ui.showVisualizer, label)
        case "visualizerMode": return picker(VisualizerMode.allCases, { $0.title }, Binding(get: { model.visualizerMode }, set: { model.visualizerMode = $0; model.ui.visualizerMode = $0.rawValue }))
        case "visualizerFps": return sl(ui.visualizerFps, 30...120, unit: " fps")
        case "traceWidth": return sl(ui.traceWidth, 0.8...3.5, step: 0.1)
        case "traceGlow": return sl(ui.traceGlow, 0...45, unit: "%")
        case "traceOpacity": return sl(ui.traceOpacity, 20...100, unit: "%")
        case "followLine": return sw(m.lyricsPrefs.followCurrentLine, label)
        case "lyricsGlow": return sw(ui.lyricsGlow, label)
        case "lyricsStatus":
            return AnyView(VStack(alignment: .trailing, spacing: 2) {
                Text(model.now.map { $0.title + " · " + $0.artist } ?? tr("Henüz çalan parça yok.")).font(.system(size: 13)).lineLimit(1)
                Text(model.lyricsStatus).font(.system(size: 12)).foregroundStyle(model.theme.muted).lineLimit(2)
            }.frame(maxWidth: 300, alignment: .trailing))
        // Ses
        case "automaticOutput": return sw(m.audioPrefs.automaticOutput, label)
        case "device": return AnyView(AudioOutputPanel(inSettings: true).frame(maxWidth: 420, alignment: .leading))
        case "exclusive": return sw(m.audioPrefs.exclusive, label)
        case "hogMode": return sw(m.audioPrefs.hogMode, label)
        case "crossfade":
            return picker(PlaybackPreferences.crossfadeChoices, { $0 == 0 ? tr("Kapalı · özgün örnekler") : trf("{} saniye", $0) },
                          Binding(get: { model.playbackPrefs.crossfadeSeconds }, set: { model.playbackPrefs.crossfadeSeconds = $0; model.audio.setCrossfade(seconds: $0); if model.now != nil { model.signalRaw = model.audio.signal } }), width: 260)
        case "replayGain": return picker([GainMode.off, .track, .album], { [tr("Kapalı"), tr("Parça"), tr("Albüm")][$0.rawValue] }, m.audioPrefs.replayGain, width: 200)
        case "preamp": return sl(m.audioPrefs.preampDb, -12...12, step: 0.5, unit: " dB")
        case "preventClipping": return sw(m.audioPrefs.preventClipping, label)
        case "pcmLimits": return AnyView(PcmLimitsControl())
        // Ekolayzır
        case "eqEnabled": return sw(Binding(get: { model.equalizerPrefs.enabled }, set: { model.equalizerPrefs.enabled = $0; draft.changed() }), label)
        case "eqPresets": return AnyView(EqualizerPresetsControl())
        case "eqPreamp": return AnyView(EqualizerPreampControl())
        case "eqBands": return AnyView(EqualizerBandsControl())
        case "crossfeed": return picker(CrossfeedLevel.allCases, { $0.choice }, Binding(get: { model.equalizerPrefs.crossfeed }, set: { model.equalizerPrefs.crossfeed = $0; draft.changed() }), width: 300)
        // Müzik arşivi
        case "folders": return AnyView(FoldersControl())
        case "scan": return AnyView(ScanControl())
        case "formatsHelp":
            return AnyView(Text(FFmpegTools.ffmpeg == nil ? tr("FFmpeg yok · Terminal’de “brew install ffmpeg”") : tr("FFmpeg bulundu")).font(.system(size: 12)).foregroundStyle(model.theme.muted))
        case "dataFolder": return button("Veri klasörünü Finder’da göster") { NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: Paths.data)]) }
        case "appOnly": return AnyView(AppOnlyControl())
        case "tagHistory": return AnyView(TagHistoryControl())
        case "photosEnabled": return sw(m.photoPrefs.enabled, label)
        case "photosOnCards": return sw(m.photoPrefs.onCards, label)
        case "lyricsAutoSearch": return sw(m.lyricsPrefs.autoSearch, label)
        // Hesaplar
        case "scrobbleWhat", "lastfm": return AnyView(EmptyView())
        case "nowPlaying": return AnyView(ScrobbleNowPlayingControl())
        case "scrobbleQueue": return AnyView(ScrobbleQueueControl())
        case "listenbrainz": return AnyView(ListenBrainzControl())
        // Bakım
        case "autoCheck": return sw(Binding(get: { model.updatePrefs.autoCheck }, set: { model.updatePrefs.autoCheck = $0; model.updatePrefs.save(); model.maintenanceRevision += 1 }), label)
        case "updateNow": return AnyView(UpdateControl())
        case "backupList": return AnyView(BackupControl())
        case "diagnostics": return AnyView(DiagnosticsControl())
        case "licences": return AnyView(LicenceControl())
        default: return nil
        }
    }
    func saveSignal() { try? PlayerJson.write(SignalDisplayPreferences.path, model.signalDisplay, pretty: true) }
}

// MARK: - Library controls

struct FoldersControl: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    /// A folder that is not there now (an external disk not connected, a moved folder) says so; its tracks
    /// stay in the library until the disk is back or the folder is removed.
    static func status(_ root: String) -> String? {
        var dir: ObjCBool = false
        return FileManager.default.fileExists(atPath: root, isDirectory: &dir) && dir.boolValue ? nil : tr("Bulunamadı: disk bağlı olmayabilir ya da klasör taşınmış olabilir.")
    }
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(model.roots, id: \.self) { root in
                HStack {
                    let status = Self.status(root)
                    Image(systemName: status == nil ? "folder" : "exclamationmark.triangle").foregroundStyle(status == nil ? theme.muted : theme.accent)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(root).lineLimit(1).truncationMode(.middle)
                        if let status { Text(status).font(.system(size: 11)).foregroundStyle(theme.muted) }
                    }
                    Spacer()
                    Button(tr("Kaldır")) { model.removeRoot(root) }.buttonStyle(FButtonStyle(padding: EdgeInsets(top: 6, leading: 10, bottom: 6, trailing: 10)))
                }
                .padding(10).background(RoundedRectangle(cornerRadius: theme.buttonRadius).fill(theme.control))
            }
            if model.roots.isEmpty { Text(tr("Henüz klasör eklenmedi.")).font(.system(size: 13)).foregroundStyle(theme.muted) }
            Button(tr("Klasör ekle")) { model.addFolder() }.buttonStyle(FButtonStyle(background: theme.accent, foreground: theme.onAccent))
        }
    }
}

struct ScanControl: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    var body: some View {
        VStack(alignment: .trailing, spacing: 6) {
            HStack(spacing: 8) {
                Button(tr("Yeniden tara")) { model.rescan() }.buttonStyle(FButtonStyle()).disabled(model.scanning)
                Button(tr("Tüm etiketleri yeniden oku")) { model.rescan(force: true) }.buttonStyle(FButtonStyle()).disabled(model.scanning)
                if model.scanning { Button(tr("Taramayı durdur")) { model.cancelScan() }.buttonStyle(FButtonStyle()) }
            }
            Text(model.status.isEmpty ? trc(model.library.count, " parça", grouped: true) : model.status).font(.system(size: 12)).foregroundStyle(theme.muted).lineLimit(1)
        }
    }
}

/// LibrarySettings.cs "Etiketler": the app-only switch is saved at once, like Windows.
struct AppOnlyControl: View {
    @Environment(\.theme) var theme
    @Local private var appOnly = TagEditingPreferences.load().appOnly
    var body: some View {
        VStack(alignment: .trailing, spacing: 6) {
            RowSwitch(isOn: Binding(get: { appOnly }, set: { v in appOnly = v; var p = TagEditingPreferences(); p.appOnly = v; p.save() }), label: tr("Etiketleri yalnızca Faemyr'de değiştir"))
            if !appOnly {
                Text(tr("Yalnızca FLAC dosyalarına yazılır.")).font(.system(size: 11)).foregroundStyle(theme.accent)
            }
        }
    }
}

struct TagHistoryControl: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    var body: some View {
        VStack(alignment: .trailing, spacing: 6) {
            Button(tr("Etiket geçmişi…")) { TagHistoryWindow.open(model) }.buttonStyle(FButtonStyle())
            Text(model.tagOverrides.count == 0 ? tr("Yalnızca Faemyr'de geçerli bir etiket değişikliği yok.") : trn("{0:N0} parçada yalnızca Faemyr'de geçerli etiket değişikliği var.", model.tagOverrides.count))
                .font(.system(size: 11)).foregroundStyle(theme.muted).multilineTextAlignment(.trailing).frame(maxWidth: 260, alignment: .trailing)
        }
    }
}

// MARK: - Equalizer (EqualizerSettings.cs)

/// The equalizer's editable text fields are shared by several rows (preset, preamp, bands), so they live here
/// for as long as the settings window is open. Edits reach the engine 180 ms after the last change, as on Windows.
@MainActor @Observable final class EqualizerDraft {
    struct Row: Identifiable { let id = UUID(); var on: Bool; var type: EqualizerBandType; var frequency: String; var gain: String; var q: String }
    @ObservationIgnored weak var model: AppModel?
    var rows: [Row] = []
    var preamp = "0"
    var presetName = ""
    var selectedPreset = ""
    var validation = ""
    var curve: EqualizerDesign?
    @ObservationIgnored var pending: DispatchWorkItem?

    init(_ model: AppModel) {
        self.model = model
        selectedPreset = model.equalizerPrefs.presetName; presetName = model.equalizerPrefs.presetName
        load(); drawCurve()
    }
    var flat: String { tr("Düz") }

    static func number(_ v: Double) -> String { trimmedNumber(v, 2) }
    static func parse(_ text: String) -> Double? {
        let t = text.trimmingCharacters(in: .whitespaces)
        let f = NumberFormatter(); f.locale = L.locale; f.numberStyle = .decimal
        if let n = f.number(from: t)?.doubleValue, n.isFinite { return n }
        if let n = Double(t), n.isFinite { return n }
        return nil
    }
    func load() {
        guard let model else { return }
        rows = model.equalizerPrefs.bands.map { Row(on: $0.enabled, type: $0.type, frequency: Self.number($0.frequency), gain: Self.number($0.gainDb), q: Self.number($0.q)) }
        preamp = Self.number(model.equalizerPrefs.preampDb)
    }
    /// Reads every field; on success the preferences hold exactly what is shown.
    func read() -> Bool {
        guard let model else { return false }
        guard let pre = Self.parse(preamp), pre >= EqualizerPreferences.minPreamp, pre <= 0 else { validation = tr("Ön kazancı −30 ile 0 dB arasında gir."); return false }
        var bands: [EqualizerBand] = []
        for (i, r) in rows.enumerated() {
            guard let f = Self.parse(r.frequency), let g = Self.parse(r.gain), let q = Self.parse(r.q) else { validation = trf("Bant {}: frekans, kazanç ve Q için sayı gir.", i + 1); return false }
            let band = EqualizerBand(r.type, f, g, q, enabled: r.on)
            guard band.valid else { validation = trf("Bant {}: frekans 10–40000 Hz, kazanç −24 ile +24 dB, Q 0,1 ile 20 arasında olmalı.", i + 1); return false }
            bands.append(band)
        }
        model.equalizerPrefs.preampDb = pre; model.equalizerPrefs.bands = bands; return true
    }
    func drawCurve() {
        guard let model else { return }
        curve = EqualizerDesign.create(EqualizerProfile(enabled: true, preampDb: model.equalizerPrefs.preampDb, bands: model.equalizerPrefs.bands), 48000)
    }
    func changed() {
        pending?.cancel()
        let w = DispatchWorkItem { [weak self] in
            guard let self, let model = self.model else { return }
            if self.read() { self.validation = ""; self.drawCurve(); model.applyEqualizerLive(model.equalizerPrefs.profile) }
        }
        pending = w; DispatchQueue.main.asyncAfter(deadline: .now() + 0.18, execute: w)
    }
    func choosePreset(_ name: String) {
        guard let model else { return }
        if name == flat { model.equalizerPrefs.bands = []; model.equalizerPrefs.preampDb = 0; model.equalizerPrefs.presetName = ""; selectedPreset = "" }
        else if let p = model.equalizerPrefs.presets.first(where: { $0.name == name }) {
            model.equalizerPrefs.bands = p.bands; model.equalizerPrefs.preampDb = p.preampDb; model.equalizerPrefs.presetName = p.name; selectedPreset = p.name; presetName = p.name
        }
        load(); changed()
    }
    func store(_ preset: EqualizerPreset) {
        guard let model else { return }
        model.equalizerPrefs.presets.removeAll { $0.name.caseInsensitiveCompare(preset.name) == .orderedSame }
        model.equalizerPrefs.presets.append(preset); model.equalizerPrefs.presetName = preset.name; selectedPreset = preset.name
    }
    func savePreset() {
        guard let model else { return }
        let name = presetName.trimmingCharacters(in: .whitespaces)
        guard !name.isEmpty else { validation = tr("Ön ayar için bir ad gir."); return }
        guard read() else { return }
        store(EqualizerPreset(name: name, preampDb: model.equalizerPrefs.preampDb, bands: model.equalizerPrefs.bands))
        validation = tr("Ön ayar kaydedildi. Kalıcı olması için Kaydet'e bas.")
    }
    func deletePreset() {
        guard let model, !selectedPreset.isEmpty else { return }
        model.equalizerPrefs.presets.removeAll { $0.name == selectedPreset }; model.equalizerPrefs.presetName = ""; selectedPreset = ""
    }
    func flatten() {
        guard let model else { return }
        model.equalizerPrefs.bands = []; model.equalizerPrefs.preampDb = 0; model.equalizerPrefs.presetName = ""; selectedPreset = ""; load(); changed()
    }
    func importFile() {
        guard let model else { return }
        let panel = NSOpenPanel(); panel.title = tr("AutoEQ / Equalizer APO dosyası içe aktar…"); panel.allowedContentTypes = [.plainText]; panel.allowsOtherFileTypes = true
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            let size = (try FileManager.default.attributesOfItem(atPath: url.path)[.size] as? Int) ?? 0
            if size > 1024 * 1024 { throw MetadataError.message(tr("Dosya bir parametrik EQ profili için fazla büyük.")) }
            var name = url.deletingPathExtension().lastPathComponent.replacingOccurrences(of: "ParametricEQ", with: "", options: .caseInsensitive).trimmingCharacters(in: CharacterSet(charactersIn: " -_"))
            if name.isEmpty { name = tr("İçe aktarılan profil") }
            let text = try String(contentsOf: url, encoding: .utf8)
            let result = ParametricEqualizerFile.parse(text, name: name)
            if result.preset.bands.isEmpty { validation = tr("Dosyada kullanılabilir filtre bulunamadı.") + (result.warnings.isEmpty ? "" : "\n" + result.warnings.joined(separator: "\n")); return }
            model.equalizerPrefs.bands = result.preset.bands; model.equalizerPrefs.preampDb = result.preset.preampDb; model.equalizerPrefs.enabled = true
            store(result.preset); presetName = result.preset.name; load(); drawCurve(); model.applyEqualizerLive(model.equalizerPrefs.profile)
            validation = trf("İçe aktarıldı: {} · {} bant.", result.preset.name, result.preset.bands.count) + (result.warnings.isEmpty ? "" : "\n" + result.warnings.joined(separator: "\n"))
        } catch { validation = tr("Dosya okunamadı: ") + error.localizedDescription }
    }
}

struct EqualizerPresetsControl: View {
    @Environment(AppModel.self) var model
    @Environment(EqualizerDraft.self) var draft
    var body: some View {
        @Bindable var draft = draft
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                FPicker(items: [draft.flat] + model.equalizerPrefs.presets.map(\.name), label: { $0 },
                        selection: Binding(get: { draft.selectedPreset.isEmpty ? draft.flat : draft.selectedPreset }, set: { draft.choosePreset($0) }), height: 36).frame(width: 240)
                Button(tr("AutoEQ / Equalizer APO dosyası içe aktar…")) { draft.importFile() }.buttonStyle(FButtonStyle())
                Button(tr("Ön ayarı sil")) { draft.deletePreset() }.buttonStyle(FButtonStyle()).disabled(draft.selectedPreset.isEmpty)
            }
            HStack(spacing: 8) {
                FTextField(placeholder: tr("Ön ayar adı"), text: $draft.presetName).frame(width: 240)
                Button(tr("Ön ayarı kaydet")) { draft.savePreset() }.buttonStyle(FButtonStyle())
            }
        }
    }
}

struct EqualizerPreampControl: View {
    @Environment(EqualizerDraft.self) var draft
    var body: some View {
        @Bindable var draft = draft
        FTextField(placeholder: "0", text: $draft.preamp).frame(width: 120).onChange(of: draft.preamp) { draft.changed() }
            .accessibilityLabel(tr("Ön kazanç (dB) · −30 ile 0"))
    }
}

struct EqualizerBandsControl: View {
    @Environment(EqualizerDraft.self) var draft
    @Environment(\.theme) var theme
    var body: some View {
        @Bindable var draft = draft
        VStack(alignment: .leading, spacing: 8) {
            EqualizerCurve(design: draft.curve).frame(height: 150).padding(10)
                .background(RoundedRectangle(cornerRadius: theme.cardRadius).fill(theme.control))
                .accessibilityLabel(tr("Tepki eğrisi · 48 kHz"))
            if let d = draft.curve {
                let points = (0..<240).map { d.responseDb(20 * pow(1000, Double($0) / 239)) }
                let range = max(12, ceil((points.map(abs).max() ?? 0) / 6) * 6)
                Text(trf("Etkin ön kazanç {} dB · en yüksek yükseltme {} dB · {} etkin bant · aralık ±{} dB",
                         String(format: "%+.1f", d.effectivePreampDb).replacingOccurrences(of: "+0.0", with: "0.0"), String(format: "%.1f", d.peakBoostDb), d.filters.count, Int(range)))
                    .font(.system(size: 12)).foregroundStyle(theme.muted)
            }
            HStack(spacing: 8) {
                Color.clear.frame(width: 28)
                Text(tr("Tür")).frame(width: 150, alignment: .leading)
                Text(tr("Frekans (Hz)")).frame(width: 110, alignment: .leading)
                Text(tr("Kazanç (dB)")).frame(width: 100, alignment: .leading)
                Text("Q").frame(width: 80, alignment: .leading)
            }.font(.system(size: 12)).foregroundStyle(theme.muted).padding(.top, 6)
            ForEach($draft.rows) { $row in
                HStack(spacing: 8) {
                    Toggle("", isOn: $row.on).labelsHidden().toggleStyle(FCheckboxStyle()).frame(width: 28).help(tr("Bandı etkinleştir"))
                    FPicker(items: EqualizerBandType.allCases, label: { $0.title }, selection: $row.type, height: 36).frame(width: 150)
                    FTextField(placeholder: "", text: $row.frequency).frame(width: 110)
                    FTextField(placeholder: "", text: $row.gain).frame(width: 100)
                    FTextField(placeholder: "", text: $row.q).frame(width: 80)
                    Button("×") { draft.rows.removeAll { $0.id == row.id }; draft.changed() }.buttonStyle(FButtonStyle(padding: EdgeInsets(top: 6, leading: 12, bottom: 6, trailing: 12))).help(tr("Bandı sil"))
                }
                .onChange(of: row.on) { draft.changed() }.onChange(of: row.type) { draft.changed() }
                .onChange(of: row.frequency) { draft.changed() }.onChange(of: row.gain) { draft.changed() }.onChange(of: row.q) { draft.changed() }
            }
            HStack(spacing: 8) {
                Button(tr("Bant ekle")) { draft.rows.append(.init(on: true, type: .peak, frequency: "1000", gain: "0", q: "1")); draft.changed() }
                    .buttonStyle(FButtonStyle()).disabled(draft.rows.count >= EqualizerPreferences.maxBands)
                Button(tr("Düzle")) { draft.flatten() }.buttonStyle(FButtonStyle())
            }.padding(.top, 4)
            if !draft.validation.isEmpty { Text(draft.validation).font(.system(size: 13)).foregroundStyle(theme.accent).fixedSize(horizontal: false, vertical: true) }
        }
    }
}

/// Response curve 20 Hz–20 kHz, auto-ranged in 6 dB steps (at least ±12 dB), with a dashed 0 dB axis.
struct EqualizerCurve: View {
    @Environment(\.theme) var theme
    let design: EqualizerDesign?
    var body: some View {
        Canvas { ctx, size in
            guard let d = design else { return }
            let points = (0..<240).map { d.responseDb(20 * pow(1000, Double($0) / 239)) }
            let range = max(12, ceil((points.map(abs).max() ?? 0) / 6) * 6)
            func y(_ db: Double) -> Double { size.height / 2 - db / range * (size.height / 2 - 4) }
            var axis = Path(); axis.move(to: CGPoint(x: 0, y: y(0))); axis.addLine(to: CGPoint(x: size.width, y: y(0)))
            ctx.stroke(axis, with: .color(theme.line), style: StrokeStyle(lineWidth: 1, dash: [4, 4]))
            var p = Path(); p.move(to: CGPoint(x: 0, y: y(points[0])))
            for i in 1..<points.count { p.addLine(to: CGPoint(x: Double(i) * size.width / Double(points.count - 1), y: y(points[i]))) }
            ctx.stroke(p, with: .color(theme.accent), style: StrokeStyle(lineWidth: 2, lineJoin: .round))
        }
    }
}
