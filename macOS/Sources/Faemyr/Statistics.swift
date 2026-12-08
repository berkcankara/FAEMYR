import SwiftUI
import AppKit
import FaemyrCore

/// Listening statistics page (StatisticsView.cs): period, five tiles, listening by month for a year, and the most
/// played tracks, albums and artists in one to three columns depending on the window width.
struct StatisticsView: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    var body: some View {
        let sum = model.statsSummary
        GeometryReader { geo in
            let columns = geo.size.width >= 1080 ? 3 : geo.size.width >= 700 ? 2 : 1
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    HStack {
                        FPicker(items: periods, label: { model.statsLabel($0) }, selection: Binding(get: { model.statsRange }, set: { model.statsRange = $0; model.refresh() }), height: 40)
                            .frame(width: 220).accessibilityLabel(tr("İstatistik dönemi"))
                        Spacer()
                    }
                    if sum.empty {
                        VStack(spacing: 10) {
                            Icon(name: "stats", size: 44, color: theme.accent)
                            Text(tr("Bu dönemde dinleme kaydı yok.")).font(theme.font(22, .semibold)).multilineTextAlignment(.center).padding(.top, 8)
                            Text(tr("Parça dinledikçe en çok dinlediğin parçalar, albümler ve sanatçılar burada görünür.")).font(theme.font(14)).foregroundStyle(theme.muted).multilineTextAlignment(.center)
                        }.frame(maxWidth: 440).padding(.vertical, 24).frame(maxWidth: .infinity).padding(20).background(card)
                    } else {
                        let tiles: [(String, String)] = [(tr("Dinleme süresi"), AppModel.listeningTime(sum.seconds)), (tr("Dinleme"), numberText(sum.plays)), (tr("Farklı parça"), numberText(sum.tracks)), (tr("Albüm"), numberText(sum.albums)), (tr("Sanatçı"), numberText(sum.artists))]
                        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 12), count: columns == 3 ? 5 : columns == 2 ? 3 : 2), spacing: 12) {
                            ForEach(tiles, id: \.0) { t in
                                VStack(alignment: .leading, spacing: 6) {
                                    Text(t.0).font(theme.font(12)).foregroundStyle(theme.muted)
                                    Text(t.1).font(theme.font(26, .semibold)).lineLimit(1).minimumScaleFactor(0.6)
                                }.frame(maxWidth: .infinity, alignment: .leading).padding(EdgeInsets(top: 16, leading: 18, bottom: 16, trailing: 18)).background(card)
                                .accessibilityElement(children: .combine)
                            }
                        }
                        if let months = sum.months { monthChart(months) }
                        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 16, alignment: .top), count: columns), alignment: .leading, spacing: 16) {
                            listCard(tr("En çok dinlenen parçalar"), sum.topTracks.enumerated().map { i, t in
                                Row(rank: i + 1, cover: cover(t.track, nil), round: false, title: t.title, detail: t.artist, trailing: plays(t.plays, t.seconds),
                                    help: t.track != nil ? tr("Çalmak için tıkla") : tr("Bu parça artık arşivde değil"),
                                    action: t.track.map { track in { Task { await model.playFromStatistics(sum.topTracks.compactMap(\.track), track) } } }) })
                            listCard(tr("En çok dinlenen albümler"), sum.topAlbums.enumerated().map { i, a in
                                Row(rank: i + 1, cover: cover(a.sample, a.key), round: false, title: a.title, detail: a.artist, trailing: plays(a.plays, a.seconds),
                                    help: a.inLibrary ? tr("Albümü aç") : tr("Bu albüm artık arşivde değil"), action: a.inLibrary ? { model.openAlbum(a.key) } : nil) })
                            listCard(tr("En çok dinlenen sanatçılar"), sum.topArtists.enumerated().map { i, a in
                                Row(rank: i + 1, cover: cover(a.sample, nil), round: true, title: a.name, detail: AppModel.listeningTime(a.seconds), trailing: plays(a.plays, a.seconds),
                                    help: a.inLibrary ? tr("Sanatçı profilini aç") : "", action: a.inLibrary ? { model.openArtist(a.name) } : nil) })
                        }
                    }
                    Text(note(sum)).font(theme.font(12)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true).padding(.horizontal, 4)
                }
                .padding(.bottom, 24)
            }
            .scrollIndicators(theme.ui.autoHideScrollbars ? .automatic : .visible)
        }
    }
    var periods: [StatsRange] { [.allTime, .last30Days] + model.statsYears.map { StatsRange.year($0) } }
    var card: some View { RoundedRectangle(cornerRadius: theme.panelRadius, style: .continuous).fill(theme.surface) }
    func plays(_ n: Int, _ seconds: Double) -> String { n > 0 ? trn("{0:N0} kez", n) : AppModel.listeningTime(seconds) }
    func cover(_ t: Track?, _ key: String?) -> String? {
        if let t, t.cover.fileExists { return t.cover }
        let k = key ?? t?.albumKey ?? ""; return k.isEmpty ? nil : model.library.first { $0.albumKey == k && $0.cover.fileExists }?.cover
    }
    func note(_ s: ListeningSummary) -> String {
        let source = s.range == .allTime ? tr("Tüm zamanlar, Faemyr’in parça başına tuttuğu toplamlardan hesaplanır. Bir parça yarısına kadar (en fazla 30 saniye) dinlenince bir dinleme sayılır.")
                                         : tr("Bu dönem, her dinlemeyi tarihiyle kaydeden dinleme günlüğünden hesaplanır. Bir parça yarısına kadar (en fazla 30 saniye) dinlenince bir dinleme sayılır.")
        let f = DateFormatter(); f.locale = L.locale; f.dateFormat = "d MMMM yyyy"
        let log = s.logStarted.map { trn("Dinleme günlüğü {0} tarihinden beri tutuluyor; yıllık ve 30 günlük özetler bundan önceki dinlemeleri içermez.", f.string(from: $0)) }
            ?? tr("Dinleme günlüğü bu sürümle başladı; yıllık ve 30 günlük özetler bundan sonraki dinlemelerden oluşur.")
        return source + " " + log + " " + tr("Bu veriler yalnızca bu bilgisayarda tutulur ve hiçbir yere gönderilmez.")
    }
    func monthChart(_ months: [Double]) -> some View {
        let peak = max(1, months.max() ?? 1), names = { let f = DateFormatter(); f.locale = L.locale; return f.shortMonthSymbols ?? [] }()
        return VStack(alignment: .leading, spacing: 16) {
            Text(tr("Aylara göre dinleme")).font(theme.font(17, .semibold))
            HStack(alignment: .bottom, spacing: 6) {
                ForEach(0..<12, id: \.self) { i in
                    VStack(spacing: 6) {
                        Spacer(minLength: 0)
                        UnevenRoundedRectangle(topLeadingRadius: 5, bottomLeadingRadius: 2, bottomTrailingRadius: 2, topTrailingRadius: 5)
                            .fill(months[i] > 0 ? theme.accent : theme.line).frame(maxWidth: 42).frame(height: months[i] > 0 ? max(4, 110 * months[i] / peak) : 2)
                            .help(AppModel.listeningTime(months[i]))
                        Text(names.indices.contains(i) ? names[i] : "").font(theme.font(11)).foregroundStyle(theme.muted).lineLimit(1)
                    }.frame(maxWidth: .infinity)
                }
            }.frame(height: 150)
        }.padding(20).background(card)
    }
    struct Row: Identifiable { let id = UUID(); let rank: Int; let cover: String?; let round: Bool; let title, detail, trailing, help: String; let action: (() -> Void)? }
    func listCard(_ title: String, _ rows: [Row]) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(theme.font(17, .semibold)).padding(.bottom, 8)
            ForEach(rows) { r in StatRowView(row: r) }
        }.padding(20).frame(maxWidth: .infinity, alignment: .leading).background(card)
    }
}

struct StatRowView: View {
    @Environment(\.theme) var theme
    let row: StatisticsView.Row
    @Local private var hover = false
    var body: some View {
        Button { row.action?() } label: {
            HStack(spacing: 10) {
                Text("\(row.rank)").font(theme.font(13, .semibold)).foregroundStyle(theme.muted).frame(width: 22, alignment: .trailing)
                ZStack { RoundedRectangle(cornerRadius: 6).fill(theme.control); Thumb(path: row.cover, pixels: 96, radius: row.round ? 18 : 6) }
                    .frame(width: 36, height: 36).clipShape(row.round ? AnyShape(Circle()) : AnyShape(RoundedRectangle(cornerRadius: 6)))
                VStack(alignment: .leading, spacing: 2) {
                    Text(row.title).font(theme.font(14, .semibold)).lineLimit(1)
                    Text(row.detail).font(theme.font(12)).foregroundStyle(theme.muted).lineLimit(1)
                }
                Spacer(minLength: 6)
                Text(row.trailing).font(theme.font(12)).foregroundStyle(theme.muted).lineLimit(1)
            }
            .padding(.vertical, 5).padding(.horizontal, 6)
            .background(RoundedRectangle(cornerRadius: theme.buttonRadius).fill(hover && row.action != nil ? theme.hover : .clear))
            .contentShape(Rectangle()).opacity(row.action == nil ? 0.6 : 1)
        }
        .buttonStyle(.plain).disabled(row.action == nil).onHover { hover = $0 }
        .help(row.help).accessibilityLabel(row.title + ", " + row.detail + ", " + row.trailing)
    }
}
