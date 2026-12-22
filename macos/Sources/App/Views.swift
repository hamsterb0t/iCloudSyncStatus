import SwiftUI
import SyncCore
import UniformTypeIdentifiers

extension SyncState {
    var color: Color {
        switch self {
        case .ok: return .green
        case .syncing, .checking: return .accentColor
        case .error: return .red
        case .stale: return .orange
        case .hidden, .noFolder, .noAccess: return .gray
        }
    }
    var glyph: String {
        switch self {
        case .ok: return "checkmark"
        case .syncing, .checking: return "arrow.triangle.2.circlepath"
        case .error, .stale: return "exclamationmark.triangle.fill"
        case .hidden: return "info"
        case .noFolder, .noAccess: return "icloud.slash.fill"
        }
    }
}

struct Card: ViewModifier {
    var border: Color = Color.primary.opacity(0.12)
    func body(content: Content) -> some View {
        content.background(RoundedRectangle(cornerRadius: 9).fill(Color(nsColor: .controlBackgroundColor)))
            .overlay(RoundedRectangle(cornerRadius: 9).strokeBorder(border))
    }
}

struct Flyout: View {
    @ObservedObject var model: Model
    var s: Snapshot { model.snap }

    var body: some View {
        VStack(spacing: 0) {
            header
            status.padding(.horizontal, 12)
            if !s.nameIssues.isEmpty && !s.autoFix && (!model.hideNames || model.demo) { banner.padding(.horizontal, 12).padding(.top, 6) }
            tabs
            Divider()
            search.padding(.horizontal, 12).padding(.vertical, 8)
            bar
            list.frame(maxWidth: .infinity, maxHeight: .infinity)
            Divider()
            totals
            Divider()
            footer
        }
        .font(.system(size: 12.5))
        .frame(width: 392, height: 620)
        .background(Color(nsColor: .windowBackgroundColor))
    }

    var header: some View {
        HStack(spacing: 6) {
            Image(systemName: "icloud").foregroundColor(.accentColor).font(.system(size: 16))
            Text(verbatim: "iCloud Drive").font(.system(size: 15, weight: .bold))
            Spacer()
            IconButton(name: "arrow.clockwise", help: L.t("menu.rescan")) { model.engine?.rescan() }.disabled(s.scanning)
            Menu {
                Button(L.t("menu.settings")) { model.openSettings() }
                Button(L.t("menu.icloud")) { model.openICloudSettings() }
                Divider()
                Button(L.t("names.menu")) { s.nameIssues.isEmpty ? model.info(L.t("names.title"), L.t("names.none")) : model.askFixNames() }
                Button(L.t("menu.restart")) { model.restart() }
                Divider()
                Button(L.t("menu.clearActivity")) { model.engine?.clearActivity() }
                if s.ignored > 0 { Button(L.t("menu.showIgnored", L.num(s.ignored))) { model.engine?.clearIgnored() } }
                Divider()
                Button(L.t("menu.quit")) { NSApp.terminate(nil) }
            } label: { Image(systemName: "gearshape").font(.system(size: 14)) }
                .menuStyle(.borderlessButton).menuIndicator(.hidden).frame(width: 28).accessibilityLabel(L.t("menu.title"))
        }
        .padding(.horizontal, 14).frame(height: 48)
    }

    var status: some View {
        HStack(spacing: 12) {
            ZStack { Circle().fill(s.state.color).frame(width: 36, height: 36); Image(systemName: s.state.glyph).foregroundColor(.white).font(.system(size: 15, weight: .semibold)) }
            VStack(alignment: .leading, spacing: 3) {
                Text(s.title).font(.system(size: 14, weight: .semibold))
                Text(s.subtitle).foregroundColor(.secondary).font(.system(size: 11.5)).monospacedDigit()
            }.lineLimit(1)
            Spacer(minLength: 0)
            if s.state == .error || s.state == .stale { IconButton(name: "xmark", size: 10, help: L.t("dismiss.tip")) { model.engine?.dismissWarning() } }
        }
        .padding(.horizontal, 14).frame(height: 68).modifier(Card())
        .contentShape(Rectangle()).onTapGesture { model.statusClicked() }
        .accessibilityElement(children: .combine)
    }

    var banner: some View {
        HStack(spacing: 8) {
            Image(systemName: "character.cursor.ibeam").foregroundColor(.accentColor)
            Text(L.n("names.banner", s.nameIssues.count)).lineLimit(1)
            Spacer()
            LinkButton(title: s.namesBusy ? L.t("fixing") : L.t("names.fix")) { model.askFixNames() }.disabled(s.namesBusy)
            Button { model.hideNames = true } label: { Image(systemName: "xmark").font(.system(size: 9, weight: .semibold)).foregroundStyle(.secondary) }.buttonStyle(.plain)
        }
        .padding(.horizontal, 12).frame(height: 36).modifier(Card(border: .accentColor)).help(L.t("names.tip") + " " + L.t("names.mac"))
    }

    var tabs: some View {
        HStack(spacing: 4) {
            tab(0, "tab.activity", 0); tab(1, "tab.pending", s.pending.count); tab(2, "tab.problems", s.problems.count)
            Spacer()
        }.padding(.horizontal, 12).padding(.top, 8)
    }
    func tab(_ i: Int, _ key: String, _ n: Int) -> some View {
        Button { model.tab = i } label: {
            VStack(spacing: 5) {
                HStack(spacing: 5) {
                    Text(L.t(key)).fontWeight(model.tab == i ? .semibold : .regular).foregroundColor(model.tab == i ? .primary : .secondary)
                    if n > 0 {
                        Text(n > 999 ? "999+" : "\(n)").font(.system(size: 10.5, weight: .medium)).padding(.horizontal, 6).padding(.vertical, 1)
                            .foregroundColor(i == 2 ? .white : .primary).background(Capsule().fill(i == 2 ? Color.red : Color.primary.opacity(0.1)))
                    }
                }.frame(height: 20)
                Capsule().fill(model.tab == i ? Color.accentColor : .clear).frame(width: 20, height: 3)
            }.padding(.horizontal, 8).contentShape(Rectangle())
        }.buttonStyle(.plain).accessibilityAddTraits(model.tab == i ? .isSelected : [])
    }

    var search: some View {
        HStack(spacing: 6) {
            Image(systemName: "magnifyingglass").foregroundColor(.secondary)
            TextField(L.t("search"), text: $model.query).textFieldStyle(.plain)
            if !model.query.isEmpty { IconButton(name: "xmark.circle.fill", size: 12, help: L.t("cancel")) { model.query = "" } }
        }.padding(.horizontal, 10).frame(height: 32).modifier(Card())
    }

    @ViewBuilder var bar: some View {
        if model.tab == 1 && !s.pending.isEmpty {
            HStack { Text(s.transferLine).monospacedDigit(); Spacer() }.modifier(Bar())
        } else if model.tab == 2 && !s.problems.isEmpty {
            HStack { Text(L.n("problems.count", s.problems.count)); Spacer(); LinkButton(title: L.t("menu.ignoreAll")) { model.engine?.ignore(s.problems.map(\.key)) } }.modifier(Bar())
        }
    }

    @ViewBuilder var list: some View {
        let now = Date()
        switch model.tab {
        case 1: rows(model.pending, "empty.pending") { PendingRow(model: model, p: $0, now: now) }
        case 2: rows(model.problems, "empty.problems") { ProblemRow(model: model, p: $0) }
        default: rows(model.activities, "empty.activity") { ActivityRow(model: model, a: $0, now: now) }
        }
    }
    @ViewBuilder func rows<T, V: View>(_ l: [T], _ empty: String, @ViewBuilder _ row: @escaping (T) -> V) -> some View {
        if l.isEmpty {
            VStack(spacing: 10) {
                Image(systemName: model.query.isEmpty ? "checkmark.icloud" : "magnifyingglass").font(.system(size: 30, weight: .light))
                Text(L.t(!s.scanned ? "scan.running" : model.query.isEmpty ? empty : "empty.search"))
            }.foregroundColor(.secondary)
        } else {
            ScrollView(showsIndicators: !model.demo) { LazyVStack(spacing: 0) { ForEach(Array(l.enumerated()), id: \.offset) { row($0.element) } }.padding(.vertical, 4) }.id(model.tab)
        }
    }

    var sums: String { s.scanned ? L.t("totals", L.num(s.localCount), L.size(s.localBytes), L.num(s.cloudOnly)) : s.scanning ? L.t("scan.running") : "" }
    var totals: some View {
        HStack {
            ViewThatFits(in: .horizontal) { Text(sums); Text(sums.components(separatedBy: "  ")[0]) } // no room: only what is on this Mac
            Spacer(minLength: 6)
            if s.netDown + s.netUp > 1000 { Text("↓ \(L.speed(s.netDown))  ↑ \(L.speed(s.netUp))").monospacedDigit().help(L.t("net.tip")).fixedSize() }
        }.font(.system(size: 11)).foregroundColor(.secondary).lineLimit(1).padding(.horizontal, 14).frame(height: 25)
    }

    var footer: some View {
        HStack(spacing: 0) {
            FootButton(icon: "folder", title: L.t("foot.folder")) { model.openFolder() }
            FootButton(icon: "globe", title: L.t("foot.web")) { model.openWeb() }
            FootButton(icon: "gearshape", title: L.t("foot.settings")) { model.openSettings() }
        }.padding(.horizontal, 6).frame(height: 52)
    }
}

struct Bar: ViewModifier {
    func body(content: Content) -> some View {
        VStack(spacing: 0) { content.font(.system(size: 11.5)).foregroundColor(.secondary).lineLimit(1).padding(.horizontal, 16).frame(height: 28); Divider().padding(.horizontal, 12) }
    }
}
struct Hover: ViewModifier {
    @State private var on = false
    var radius: CGFloat = 6
    func body(content: Content) -> some View { content.background(RoundedRectangle(cornerRadius: radius).fill(on ? Color.primary.opacity(0.07) : .clear)).onHover { on = $0 } }
}
struct IconButton: View {
    var name: String, size: CGFloat = 14, help: String, action: () -> Void
    var body: some View {
        Button(action: action) { Image(systemName: name).font(.system(size: size)).frame(width: 28, height: 28).contentShape(Rectangle()) }
            .buttonStyle(.plain).foregroundColor(name.hasPrefix("xmark") ? .secondary : .primary).modifier(Hover()).help(help).accessibilityLabel(help)
    }
}
struct LinkButton: View {
    var title: String, action: () -> Void
    var body: some View { Button(action: action) { Text(title).foregroundColor(.accentColor).padding(.horizontal, 8).frame(height: 24).contentShape(Rectangle()) }.buttonStyle(.plain).modifier(Hover()) }
}
struct FootButton: View {
    var icon: String, title: String, action: () -> Void
    var body: some View {
        Button(action: action) {
            VStack(spacing: 4) { Image(systemName: icon).font(.system(size: 14)); Text(title).font(.system(size: 11)).foregroundColor(.secondary) }.frame(maxWidth: .infinity).frame(height: 46).contentShape(Rectangle())
        }.buttonStyle(.plain).modifier(Hover())
    }
}

struct FileRow<Trailing: View>: View {
    var path: String, title: String, sub: String, badge: String, color: Color
    var fraction = -1.0
    var subColor: Color = .secondary
    @ViewBuilder var trailing: Trailing
    var body: some View {
        HStack(spacing: 10) {
            Image(nsImage: NSWorkspace.shared.icon(for: UTType(filenameExtension: (title as NSString).pathExtension) ?? .data)).resizable().frame(width: 32, height: 32)
                .overlay(alignment: .bottomTrailing) {
                    Image(systemName: badge).font(.system(size: 8, weight: .bold)).foregroundColor(.white).frame(width: 15, height: 15)
                        .background(Circle().fill(color)).overlay(Circle().strokeBorder(Color(nsColor: .windowBackgroundColor), lineWidth: 1)).offset(x: 4, y: 3)
                }
            VStack(alignment: .leading, spacing: 3) {
                HStack { Text(title).fontWeight(.medium).lineLimit(1).truncationMode(.middle); Spacer(minLength: 4); trailing.font(.system(size: 11)).foregroundColor(.secondary).monospacedDigit() }
                if fraction >= 0 { ProgressView(value: min(1, fraction)).progressViewStyle(.linear).controlSize(.small).tint(color) }
                Text(sub).font(.system(size: 11)).foregroundColor(subColor).lineLimit(1).monospacedDigit()
            }
        }.padding(.horizontal, 12).frame(height: 54).contentShape(Rectangle()).modifier(Hover(radius: 8)).padding(.horizontal, 4).help(path).accessibilityElement(children: .combine)
    }
}

struct FileMenu: View {
    @ObservedObject var model: Model
    var path: String
    var body: some View {
        Button(L.t("menu.open")) { model.open(path) }
        Button(L.t("menu.reveal")) { model.reveal(path) }
        Divider()
        Button(L.t("menu.download")) { model.download(path) }
        Button(L.t("menu.free")) { model.freeUp(path) }
        Divider()
        Button(L.t("menu.copyPath")) { model.copy(path) }
    }
}

struct ActivityRow: View {
    @ObservedObject var model: Model
    var a: Activity, now: Date
    var look: (String, Color) {
        switch a.kind {
        case .downloaded: return ("arrow.down", .green)
        case .addedCloud, .freedUp: return ("icloud.fill", .accentColor)
        case .addedLocal: return ("plus", .accentColor)
        case .modified, .renamed: return ("pencil", .accentColor)
        case .nameFixed: return ("textformat", .purple)
        case .deleted: return ("minus", .gray)
        case .synced, .uploaded: return ("checkmark", .green)
        }
    }
    var label: String { if a.kind == .renamed, let d = a.detail, d != FS.name(a.path) { return L.t("kind.renamedFrom", d) }; return a.kind.label }
    var body: some View {
        FileRow(path: a.path, title: FS.name(a.path), sub: label + " · " + model.folder(a.path), badge: look.0, color: look.1) { Text(L.ago(a.time, now: now)) }
            .contextMenu { if a.kind == .deleted { Button(L.t("menu.copyPath")) { model.copy(a.path) } } else { FileMenu(model: model, path: a.path) } }
            .onTapGesture(count: 2) { if a.kind != .deleted { model.reveal(a.path) } }
    }
}

struct PendingRow: View {
    @ObservedObject var model: Model
    var p: Pending, now: Date
    var sub: String {
        if p.fraction >= 0 {
            var s = [L.size(p.size - p.remaining) + " / " + L.size(p.size)]
            if p.speed > 0 { s.append(L.speed(p.speed)); s.append(L.eta(Double(p.remaining) / p.speed)) }
            return s.joined(separator: " · ")
        }
        let t = p.upload ? (p.stale(now) ? L.t("up.stale", L.ago(p.since, now: now)) : L.t(p.active ? "up.active" : "up.waiting")) : L.t("down.waiting")
        return t + " · " + L.size(p.size) + " · " + model.folder(p.path)
    }
    var body: some View {
        FileRow(path: p.path, title: FS.name(p.path), sub: sub, badge: p.upload ? "arrow.up" : "arrow.down", color: p.stale(now) ? .orange : .accentColor, fraction: p.fraction) {
            Text(p.fraction >= 0 ? "\(Int(p.fraction * 100))%" : "")
        }.contextMenu { FileMenu(model: model, path: p.path) }
    }
}

struct ProblemRow: View {
    @ObservedObject var model: Model
    var p: Problem
    var body: some View {
        FileRow(path: p.path, title: FS.name(p.path), sub: p.text + " · " + model.folder(p.path), badge: "exclamationmark", color: .red, subColor: .red) { EmptyView() }
            .contextMenu {
                Button(L.t("menu.why")) { model.why(p) }
                Button(L.t("menu.ignore")) { model.engine?.ignore([p.key]) }
                Divider()
                FileMenu(model: model, path: p.path)
                Button(L.t("menu.copyError")) { model.copy(p.path + "\n" + p.text) }
            }
    }
}

struct SettingsView: View {
    @ObservedObject var model: Model
    var s: Snapshot { model.snap }
    var body: some View {
        Form {
            Section(L.t("set.general")) {
                Picker(L.t("set.language"), selection: $model.language) {
                    Text(L.t("set.system")).tag("")
                    ForEach(Array(zip(L.codes, L.names)), id: \.0) { Text(verbatim: $0.1).tag($0.0) }
                }
                Picker(L.t("set.theme"), selection: $model.theme) { ForEach(["system", "light", "dark"], id: \.self) { Text(L.t("set." + $0)).tag($0) } }
                Toggle(L.t("set.startup"), isOn: Binding(get: { model.atLogin }, set: { model.setLogin($0) }))
                Toggle(isOn: $model.notify) { two("set.notify", "set.notify.sub") }
            }
            Section(L.t("names.title")) {
                Toggle(isOn: $model.autoFix) { two("names.auto", "names.auto.sub") }
                row(Text(s.nameIssues.isEmpty ? L.t("names.none") : L.n("names.banner", s.nameIssues.count)), s.namesBusy ? "fixing" : "names.fix", s.nameIssues.isEmpty || s.namesBusy) { model.askFixNames() }
                row(two("names.other", "names.other.sub"), "choose", false) { model.otherFolder() }
                row(Text(L.t("names.undo")), "names.undo.btn", s.undoable == 0 || s.namesBusy) { model.askUndo() }
            }
            Section {
                HStack {
                    VStack(alignment: .leading, spacing: 2) { Text(verbatim: "iCloud Sync Status \(version)"); Text(L.t("set.unofficial")).font(.caption).foregroundColor(.secondary) }
                    Spacer()
                    Button("GitHub") { NSWorkspace.shared.open(homeURL) }
                }
            }
        }.formStyle(.grouped).toggleStyle(.switch).frame(width: 500).fixedSize()
    }
    func two(_ a: String, _ b: String) -> some View { VStack(alignment: .leading, spacing: 2) { Text(L.t(a)); Text(L.t(b)).font(.caption).foregroundColor(.secondary).fixedSize(horizontal: false, vertical: true) } }
    func row<V: View>(_ v: V, _ button: String, _ off: Bool, _ a: @escaping () -> Void) -> some View { HStack { v; Spacer(); Button(L.t(button), action: a).disabled(off) } }
}
