import AppKit
import ServiceManagement
import SwiftUI
import SyncCore
import UniformTypeIdentifiers
import UserNotifications

let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "2.0.0"
let homeURL = URL(string: "https://github.com/hamsterb0t/iCloudSyncStatus")!

/// State that the views show, and everything they can do
final class Model: ObservableObject {
    @Published var snap = Snapshot()
    @Published var tab = 0
    @Published var query = ""
    @Published var language = UserDefaults.standard.string(forKey: "lang") ?? "" { didSet { save("lang", language); L.use(language.isEmpty ? nil : language) } }
    @Published var theme = UserDefaults.standard.string(forKey: "theme") ?? "system" { didSet { save("theme", theme); applyTheme() } }
    @Published var notify = UserDefaults.standard.object(forKey: "notify") as? Bool ?? true { didSet { save("notify", notify) } }
    @Published var autoFix = UserDefaults.standard.bool(forKey: "fixNames") { didSet { save("fixNames", autoFix); engine?.setAutoFix(autoFix) } }
    @Published var hideNames = UserDefaults.standard.bool(forKey: "hideNames") { didSet { save("hideNames", hideNames) } }
    @Published var atLogin = SMAppService.mainApp.status == .enabled
    let engine: Engine?, demo: Bool
    var openSettings: () -> Void = {}

    init(engine: Engine?) { self.engine = engine; demo = engine == nil; L.use(language.isEmpty ? nil : language) }
    func save(_ k: String, _ v: Any) { if !demo { UserDefaults.standard.set(v, forKey: k) } }
    func applyTheme() { NSApp.appearance = theme == "system" ? nil : NSAppearance(named: theme == "dark" ? .darkAqua : .aqua) }

    func setLogin(_ on: Bool) {
        if demo { return }
        // macOS runs a downloaded app from a temporary place until it has been moved: that path is gone after a restart
        if on && Bundle.main.bundlePath.contains("/AppTranslocation/") { info(L.t("set.startup"), L.t("set.moveApp")); atLogin = false; return }
        do { if on { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() } } catch { info(L.t("set.startup"), error.localizedDescription) }
        atLogin = SMAppService.mainApp.status == .enabled
        if on && SMAppService.mainApp.status == .requiresApproval { SMAppService.openSystemSettingsLoginItems() }
    }

    // MARK: search
    private func hit(_ parts: String?...) -> Bool {
        let q = query.trimmingCharacters(in: .whitespaces)
        return q.isEmpty || parts.contains { $0?.range(of: q, options: [.caseInsensitive, .diacriticInsensitive], locale: L.locale) != nil }
    }
    var activities: [Activity] { snap.activities.filter { hit(rel($0.path)) } }
    var pending: [Pending] { snap.pending.filter { hit(rel($0.path)) } }
    var problems: [Problem] { snap.problems.filter { hit(rel($0.path), $0.text) } }
    func rel(_ p: String) -> String { p.hasPrefix(snap.root + "/") ? String(p.dropFirst(snap.root.count + 1)) : p.replacingOccurrences(of: NSHomeDirectory() + "/", with: "") }
    func folder(_ p: String) -> String { let r = FS.parent(rel(p)); return r.isEmpty ? "iCloud Drive" : r }

    // MARK: actions
    func openFolder() { if let e = engine { NSWorkspace.shared.open(Cloud.url(e.root)) } }
    func openWeb() { if !demo { NSWorkspace.shared.open(URL(string: "https://www.icloud.com/iclouddrive/")!) } }
    func openPrivacy() { NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_FilesAndFolders")!) }
    func openICloudSettings() { NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.systempreferences.AppleIDSettings")!) }
    func open(_ p: String) { NSWorkspace.shared.open(Cloud.url(p)) }
    func reveal(_ p: String) { NSWorkspace.shared.activateFileViewerSelecting([Cloud.url(p)]) }
    func copy(_ s: String) { NSPasteboard.general.clearContents(); NSPasteboard.general.setString(s, forType: .string) }
    func download(_ p: String) { run { try FileManager.default.startDownloadingUbiquitousItem(at: Cloud.url(p)) } }
    func freeUp(_ p: String) { run { try FileManager.default.evictUbiquitousItem(at: Cloud.url(p)) } }
    private func run(_ f: @escaping () throws -> Void) {
        DispatchQueue.global(qos: .userInitiated).async { do { try f() } catch { DispatchQueue.main.async { self.later("iCloud Drive", error.localizedDescription) } } }
    }
    func statusClicked() {
        switch snap.state {
        case .noAccess: openPrivacy()
        case .noFolder: openICloudSettings()
        case .error: tab = 2
        case .hidden: tab = snap.problems.isEmpty ? 1 : 2
        case .stale, .syncing: tab = 1
        case .ok, .checking: break
        }
    }
    func restart() {
        guard !demo, ask(L.t("menu.restart"), L.t("restart.ask"), L.t("restart.short")) else { return }
        let p = Process(); p.executableURL = URL(fileURLWithPath: "/usr/bin/killall"); p.arguments = ["bird"] // macOS starts it again at once
        try? p.run(); p.waitUntilExit()
        DispatchQueue.main.asyncAfter(deadline: .now() + 8) { self.engine?.rescan() } // it needs a moment before it answers
    }
    func why(_ p: Problem) { info(L.t("why.title"), L.t(p.why)) }

    func askFixNames() {
        guard let e = engine, !snap.nameIssues.isEmpty else { return }
        let names = snap.nameIssues, shown = names.prefix(8).map { "• " + FS.name($0) }.joined(separator: "\n") + (names.count > 8 ? "\n…" : "")
        let box = NSButton(checkboxWithTitle: L.t("names.auto"), target: nil, action: nil); box.state = autoFix ? .on : .off
        guard ask(L.t("names.title"), L.n("names.ask", min(names.count, Engine.batch)) + "\n\n" + shown + "\n\n" + L.t("names.mac") + "\n\n" + L.t("names.safety"), L.t("names.fix"), box) else { return }
        autoFix = box.state == .on
        e.fixNames { ok, wait, no in
            var s = [L.n("names.done", ok)]
            if wait > 0 { s.append(L.n(self.autoFix ? "names.waitAuto" : "names.wait", wait)) }
            if no > 0 { s.append(L.n("names.blocked", no)) }
            self.later(L.t("names.title"), s.joined(separator: "\n"))
        }
    }
    func askUndo() {
        guard let e = engine, ask(L.t("names.undo"), L.n("names.undo.ask", snap.undoable), L.t("names.undo.btn")) else { return }
        autoFix = false
        e.undoNames { self.later(L.t("names.undo"), L.n("names.undone", $0)) }
    }
    func otherFolder() {
        let p = NSOpenPanel(); p.canChooseDirectories = true; p.canChooseFiles = false; p.message = L.t("names.other.sub")
        NSApp.activate(ignoringOtherApps: true)
        guard p.runModal() == .OK, let u = p.url, let e = engine else { return }
        let path = u.resolvingSymlinksInPath().path, home = NSHomeDirectory()
        if e.watches(path) { if snap.nameIssues.isEmpty { info(L.t("names.title"), L.t("names.none")) } else { askFixNames() }; return } // iCloud Drive has its own, sync-aware way
        // Other places that sync: not without the same care
        if FS.under(path, home + "/Library") || FileManager.default.isUbiquitousItem(at: u) { info(L.t("names.other"), L.t("names.other.no")); return }
        if FS.under(e.root, path) || ["/", "/Users", "/Volumes", NSHomeDirectory()].contains(path) || path.hasPrefix("/System") || path.hasPrefix("/Library") || path.hasPrefix("/Applications") { info(L.t("names.other"), L.t("names.other.no")); return }
        guard ask(L.t("names.other"), path + "\n\n" + L.t("names.other.ask"), L.t("names.fix")) else { return }
        DispatchQueue.global(qos: .userInitiated).async {
            let r = Names.fixFolder(path)
            DispatchQueue.main.async { self.later(L.t("names.other"), L.n("names.done", r.0) + (r.1 > 0 ? "\n" + L.n("names.blocked", r.1) : "")) }
        }
    }

    /// From a background result: outside the main queue's own block, so that the status keeps moving behind the alert
    func later(_ title: String, _ text: String) { RunLoop.main.perform { self.info(title, text) } }
    func info(_ title: String, _ text: String) { _ = ask(title, text, L.t("ok"), nil, cancel: false) }
    func ask(_ title: String, _ text: String, _ yes: String, _ extra: NSView? = nil, cancel: Bool = true) -> Bool {
        let a = NSAlert(); a.messageText = title; a.informativeText = text; a.addButton(withTitle: yes)
        if cancel { a.addButton(withTitle: L.t("cancel")) }
        if let v = extra { v.frame.size = v.fittingSize; a.accessoryView = v }
        NSApp.activate(ignoringOtherApps: true)
        return a.runModal() == .alertFirstButtonReturn
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate, NSPopoverDelegate, UNUserNotificationCenterDelegate {
    var item: NSStatusItem!, model: Model!, settings: NSWindow?, last: Snapshot?, frame = 0, spin: Timer?
    let popover = NSPopover()

    func applicationDidFinishLaunching(_ n: Notification) {
        // A second start only shows the first one
        if let id = Bundle.main.bundleIdentifier, let other = NSRunningApplication.runningApplications(withBundleIdentifier: id).first(where: { $0 != .current }) { other.activate(options: []); NSApp.terminate(nil); return }
        let dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("iCloudSyncStatus")
        let engine = Engine(root: option("--root") ?? Engine.defaultRoot, dataDir: option("--data").map { URL(fileURLWithPath: $0) } ?? dir)
        if option("--root") != nil { engine.status = { var s = Cloud.status($0, $1); s.unsure = false; return s } } // a test folder is not in iCloud
        model = Model(engine: engine); model.applyTheme()
        model.openSettings = { [weak self] in self?.showSettings() }

        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.target = self; item.button?.action = #selector(clicked); item.button?.sendAction(on: [.leftMouseUp, .rightMouseUp])
        popover.behavior = .transient; popover.delegate = self
        popover.contentViewController = NSHostingController(rootView: Flyout(model: model))
        icon()

        engine.setAutoFix(model.autoFix)
        engine.onChange = { [weak self] in self?.update($0) }
        engine.start()
        if args.contains("--show") { DispatchQueue.main.asyncAfter(deadline: .now() + 2) { self.popover.behavior = .applicationDefined; self.show(); self.model.tab = Int(option("--show") ?? "") ?? 0 } }
        if Bundle.main.bundleIdentifier != nil {
            let c = UNUserNotificationCenter.current(); c.delegate = self
            c.requestAuthorization(options: [.alert]) { _, _ in }
        }
    }
    func applicationShouldHandleReopen(_ s: NSApplication, hasVisibleWindows f: Bool) -> Bool { show(); return false }
    func applicationDidBecomeActive(_ n: Notification) {}
    func applicationWillTerminate(_ n: Notification) { model?.engine?.stop() }

    func update(_ s: Snapshot) {
        let old = last; last = s
        if model.snap.state != s.state || popover.isShown || settings?.isVisible == true || old == nil { model.snap = s }
        icon()
        if args.contains("--log") { print("\(s.title) | \(s.subtitle) | \(s.transferLine) | \(s.activities.first.map { $0.kind.rawValue + " " + $0.path } ?? "") | \(model.engine?.transfers.raw ?? "")"); fflush(stdout) }
        guard let o = old, o.scanned, model.notify, !popover.isShown else { return }
        let new = Set(s.problems.map(\.key)).subtracting(o.problems.map(\.key))
        if !new.isEmpty { post(L.n("st.errors", s.problems.count), L.t("note.errors")) }
        for up in [false, true] {
            let a = o.transfer(upload: up), b = s.transfer(upload: up)
            batch[up] = max(batch[up] ?? 0, a.count - a.stale)
            if b.count - b.stale == 0, let n = batch[up], n > 0 { post(L.t(up ? "note.up" : "note.down"), L.n(up ? "note.up.text" : "note.down.text", n)); batch[up] = 0 }
        }
    }
    var batch: [Bool: Int] = [:]
    func post(_ title: String, _ text: String) {
        guard Bundle.main.bundleIdentifier != nil else { return }
        let c = UNMutableNotificationContent(); c.title = title; c.body = text
        UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: UUID().uuidString, content: c, trigger: nil))
    }
    func userNotificationCenter(_ c: UNUserNotificationCenter, didReceive r: UNNotificationResponse, withCompletionHandler done: @escaping () -> Void) {
        DispatchQueue.main.async { if self.model.snap.state == .error { self.model.tab = 2 }; self.show(); done() }
    }

    static func symbol(_ s: SyncState) -> String {
        switch s {
        case .ok: return "checkmark.icloud"
        case .syncing, .checking: return "arrow.triangle.2.circlepath.icloud"
        case .error, .stale: return "exclamationmark.icloud"
        case .hidden: return "icloud"
        case .noFolder, .noAccess: return "icloud.slash"
        }
    }
    func icon() {
        let s = last ?? model.snap
        let i = NSImage(systemSymbolName: AppDelegate.symbol(s.state), accessibilityDescription: s.title); i?.isTemplate = true
        item.button?.image = i
        item.button?.toolTip = "iCloud Drive – " + s.title + (s.pending.isEmpty ? "" : "\n" + s.transferLine)
        item.button?.setAccessibilityLabel("iCloud Drive, " + s.title)
    }

    @objc func clicked() {
        if NSApp.currentEvent?.type == .rightMouseUp || NSApp.currentEvent?.modifierFlags.contains(.control) == true { menu() }
        else if popover.isShown { popover.performClose(nil) } else { show() }
    }
    func show() {
        guard let b = item?.button else { return }
        if let s = last { model.snap = s }
        model.query = ""; model.engine?.uiVisible = true
        NSApp.activate(ignoringOtherApps: true)
        popover.show(relativeTo: b.bounds, of: b, preferredEdge: .minY)
        popover.contentViewController?.view.window?.makeKey()
    }
    func popoverDidClose(_ n: Notification) { model.engine?.uiVisible = false }

    func menu() {
        let m = NSMenu()
        func add(_ k: String, _ a: @escaping () -> Void) { let i = ActionItem(L.t(k), a); m.addItem(i) }
        add("menu.show") { self.show() }; add("menu.folder") { self.model.openFolder() }; add("menu.web") { self.model.openWeb() }; m.addItem(.separator())
        add("menu.rescan") { self.model.engine?.rescan() }; add("menu.restart") { self.model.restart() }; add("menu.settings") { self.showSettings() }; m.addItem(.separator())
        add("menu.quit") { NSApp.terminate(nil) }
        item.menu = m; item.button?.performClick(nil); item.menu = nil
    }

    func showSettings() {
        popover.performClose(nil)
        if settings == nil {
            let w = NSWindow(contentViewController: NSHostingController(rootView: SettingsView(model: model)))
            w.styleMask = [.titled, .closable]; w.isReleasedWhenClosed = false; w.center(); settings = w
        }
        settings?.title = L.t("menu.settings")
        NSApp.activate(ignoringOtherApps: true); settings?.makeKeyAndOrderFront(nil)
    }
}

final class ActionItem: NSMenuItem {
    let run: () -> Void
    init(_ title: String, _ run: @escaping () -> Void) { self.run = run; super.init(title: title, action: #selector(go), keyEquivalent: ""); target = self }
    required init(coder: NSCoder) { fatalError() }
    @objc func go() { run() }
}
