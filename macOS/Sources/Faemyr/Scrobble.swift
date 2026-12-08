import SwiftUI
import AppKit
import FaemyrCore

// Settings → Hesaplar (ScrobbleView.cs) row controls. Changes here apply at once, like Windows.

struct ScrobbleNowPlayingControl: View {
    @Environment(AppModel.self) var model
    @Local private var on = true
    var body: some View {
        RowSwitch(isOn: Binding(get: { on }, set: { v in on = v; let c = model.scrobbler; Task { await c.setNowPlaying(v) } }),
                  label: tr("Çalmaya başlayan parçayı “şu an dinleniyor” olarak da bildir"))
            .task(id: model.scrobbleRevision) { on = await model.scrobbler.nowPlayingEnabled }
    }
}

struct ScrobbleQueueControl: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var pending = 0
    var body: some View {
        HStack(spacing: 12) {
            Text(pending > 0 ? trn("{0:N0} dinleme gönderilmeyi bekliyor.", pending) : tr("Gönderilmeyi bekleyen dinleme yok.")).font(.system(size: 12)).foregroundStyle(theme.muted)
            Button(tr("Şimdi gönder")) { let c = model.scrobbler; Task { await c.flush(); pending = await c.pendingCount } }.buttonStyle(FButtonStyle()).disabled(pending == 0)
        }
        .task(id: model.scrobbleRevision) { pending = await model.scrobbler.pendingCount }
    }
}

struct ListenBrainzControl: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var status: ScrobbleStatus?
    @Local private var token = ""
    @Local private var note: String?
    @Local private var busy = false
    @Local private var confirmDisconnect = false

    static let time: DateFormatter = { let f = DateFormatter(); f.dateStyle = .none; f.timeStyle = .short; return f }()

    var description: String {
        guard let s = status else { return "" }
        if !s.connected { return tr("Bağlı değil.") }
        var lines = [s.reconnect ? trn("{0} hesabının izni artık geçerli değil; yeniden bağlaman gerekiyor. Bekleyen dinlemeler korunuyor.", s.user ?? "") : trn("Bağlı: {0}", s.user ?? "")]
        var facts: [String] = []
        if s.pending > 0 { facts.append(trn("{0:N0} dinleme sırada", s.pending)) }
        if s.sent > 0 { facts.append(trn("bu oturumda {0:N0} dinleme gönderildi", s.sent)) }
        if let last = s.lastSent { facts.append(trn("son gönderim {0}", Self.time.string(from: last))) }
        if s.dropped > 0 { facts.append(trn("{0:N0} dinleme servis tarafından reddedildi", s.dropped)) }
        if !facts.isEmpty { lines.append(facts.joined(separator: " · ")) }
        if !s.reconnect, let p = s.problem { lines.append(tr(p) + (s.retryAt.map { " " + trn("Yeniden deneme: {0}.", Self.time.string(from: $0)) } ?? "")) }
        return lines.joined(separator: "\n")
    }

    var body: some View {
        let _ = model.scrobbleRevision
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 8) {
                SecureField("", text: $token, prompt: Text(tr("ListenBrainz kullanıcı token'ı")).foregroundStyle(theme.muted.opacity(0.65)))
                    .textFieldStyle(.plain).font(theme.font(14)).padding(.horizontal, 12).frame(width: 300, height: 38)
                    .background(RoundedRectangle(cornerRadius: theme.buttonRadius).fill(theme.control))
                    .accessibilityLabel(tr("ListenBrainz kullanıcı token'ı"))
                Button(tr("Bağla")) { connect() }.buttonStyle(FButtonStyle(background: theme.accent, foreground: theme.onAccent)).disabled(busy || !model.scrobbler.network)
                Button(tr("Token'ı ListenBrainz'de bul")) { NSWorkspace.shared.open(URL(string: "https://listenbrainz.org/settings/")!) }.buttonStyle(FButtonStyle())
                if status?.connected == true { Button(tr("Bağlantıyı kes")) { confirmDisconnect = true }.buttonStyle(FButtonStyle()) }
            }
            Text(description + (note.map { "\n" + $0 } ?? "")).font(.system(size: 12.5)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true)
                .help(status?.detail ?? "")
            Text(tr("Kullanıcı token'ını ListenBrainz'de ayarlar sayfasında bulursun. Bağlantıyı kesmek token'ı ve bu hesap için bekleyen dinlemeleri siler."))
                .font(.system(size: 12)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true)
        }
        .task(id: model.scrobbleRevision) { status = await model.scrobbler.status() }
        .alert("Faemyr", isPresented: $confirmDisconnect) {
            Button(tr("Bağlantıyı kes"), role: .destructive) { let c = model.scrobbler; Task { await c.disconnect(); note = nil; await model.refreshScrobbleState() } }
            Button(tr("Vazgeç"), role: .cancel) {}
        } message: {
            Text(tr("ListenBrainz bağlantısı bu bilgisayardan kaldırılsın mı?") + ((status?.pending ?? 0) > 0 ? " " + trn("Bu hesap için bekleyen {0:N0} dinleme silinir.", status?.pending ?? 0) : ""))
        }
    }

    func connect() {
        busy = true; note = tr("Token denetleniyor…")
        let c = model.scrobbler, value = token
        Task {
            do { let user = try await c.connect(token: value); token = ""; note = trn("ListenBrainz bağlandı: {0}", user) }
            catch is CancellationError { note = nil }
            catch { note = error.localizedDescription }
            busy = false
            await model.refreshScrobbleState()
        }
    }
}
