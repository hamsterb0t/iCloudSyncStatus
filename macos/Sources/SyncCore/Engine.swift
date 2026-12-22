// Watches iCloud Drive. It only reads, except for file name repairs (NameFixer.swift).
import CoreServices
import Foundation
import os

private var links: [Engine.Link] = [] // one per started event stream, a few bytes each

public final class Engine {
    struct Rec { var path: String, parent: String, e: Entry, s: ItemStatus, since: Date }
    struct Dir { var path: String, parent: String, ino: UInt64 }

    public let root: String, dataDir: URL
    public var onChange: ((Snapshot) -> Void)? // main thread
    public var uiVisible = false { didSet { let v = uiVisible; q.async { self.visible = v; if v, let l = self.lastScan, Date().timeIntervalSince(l) > 60 { self.wantFull = true } } } }
    /// Replaced by tests, because iCloud is not available there
    public var status: (String, Entry) -> ItemStatus = Cloud.status

    let q = DispatchQueue(label: "sync", qos: .utility)
    var timer: DispatchSourceTimer?, stream: FSEventStreamRef?, streamRoots: [String] = []
    public let transfers = Transfers()
    var live: [String: Transfers.Live] = [:], held: [String: (live: Transfers.Live, at: Date)] = [:] // held: progress ended, but iCloud has not confirmed the file yet
    var files: [String: Rec] = [:], dirs: [String: Dir] = [:]
    var activities: [Activity] = [], ignored: Set<String> = [], changed: Set<String> = []
    var wantFull = true, scanned = false, scanning = false, access = true, exists = true, visible = false, lastScan: Date?, sweepKeys: [String] = [], sweepAt = 0
    var recheck: [String: Date] = [:], scanRoots: [String] = [], lastUpload = Date.distantPast // recheck: just changed, iCloud may not have noticed yet
    var hiddenProblems: Set<String>?, hiddenStale: Set<String>?
    var net: [String: (UInt32, UInt32)] = [:], netAt = Date(), netDown = 0.0, netUp = 0.0
    // name repair
    var nameIssues: [String: Bool] = [:] { didSet { nameList = nil } }
    var nameBlocked: [String: String] = [:] { didSet { nameList = nil } }
    /// Sorted once per change: a Mac can hold tens of thousands of split names, and Swift compares those slowly
    private var nameList: [String]?
    func openNames() -> [String] {
        if let l = nameList { return l }
        let l = nameIssues.keys.filter { nameBlocked.isEmpty || nameBlocked[$0] == nil }.map { ($0, Array($0.utf8)) }.sorted { $0.1.lexicographicallyPrecedes($1.1) }.map(\.0)
        nameList = l; return l
    }
    var history: [NameFix] = [], nextNameFix = Date.distantPast, autoFix = false, namesBusy = false, ownRenames: [String: Date] = [:]
    public var settleSeconds = 10.0, confirmSeconds = 60.0
    // Readable at once from every thread, so that a long scan ends when the app quits
    private let stopFlag = OSAllocatedUnfairLock(initialState: false)
    var stopped: Bool { get { stopFlag.withLock { $0 } } set { stopFlag.withLock { $0 = newValue } } }

    public static var defaultRoot: String { NSHomeDirectory() + "/Library/Mobile Documents/com~apple~CloudDocs" }

    public init(root: String = Engine.defaultRoot, dataDir: URL) {
        self.root = root; self.dataDir = dataDir
        try? FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
        activities = lines("activity.tsv").compactMap { l in
            let p = l.components(separatedBy: "\t")
            guard p.count == 4, let t = Double(p[0]), let k = Kind(rawValue: p[1]) else { return nil }
            return Activity(time: Date(timeIntervalSince1970: t), kind: k, path: p[2], detail: p[3].isEmpty ? nil : p[3])
        }
        ignored = Set(lines("ignored.txt"))
        history = lines("names.tsv").compactMap(NameFix.init)
    }

    func lines(_ f: String) -> [String] { ((try? String(contentsOf: dataDir.appendingPathComponent(f), encoding: .utf8)) ?? "").split(separator: "\n").map(String.init) }
    func save(_ f: String, _ l: [String]) { try? (l.joined(separator: "\n") + "\n").data(using: .utf8)?.write(to: dataDir.appendingPathComponent(f), options: .atomic) }
    func saveActivities() { save("activity.tsv", activities.map { "\($0.time.timeIntervalSince1970)\t\($0.kind.rawValue)\t\($0.path)\t\($0.detail ?? "")" }) }

    // MARK: control

    public func start() {
        FS.neverDownload()
        let t = DispatchSource.makeTimerSource(queue: q)
        t.schedule(deadline: .now(), repeating: 2, leeway: .milliseconds(300))
        t.setEventHandler { [weak self] in self?.tick() }
        t.resume(); timer = t
    }
    public func stop() { stopped = true; q.sync { timer?.cancel(); timer = nil; closeStream() } }
    public func rescan() { q.async { self.wantFull = true; self.nameBlocked = [:]; self.tick() } }
    /// Runs one round now and returns the result (tests)
    public func step(full: Bool = false) -> Snapshot { q.sync { if full { wantFull = true }; tick(); return snapshot() } }
    public func setAutoFix(_ on: Bool) { q.async { self.autoFix = on; self.nextNameFix = .distantPast; self.publish() } }
    public func clearActivity() { q.async { self.activities = []; self.saveActivities(); self.publish() } }
    public func ignore(_ keys: [String]) { q.async { self.ignored.formUnion(keys); self.save("ignored.txt", self.ignored.sorted()); self.publish() } }
    public func clearIgnored() { q.async { self.ignored = []; self.save("ignored.txt", []); self.publish() } }
    /// Hides the current warning; a new problem shows it again
    public func dismissWarning() { q.async { let s = self.snapshot(); if s.state == .error { self.hiddenProblems = Set(s.problems.map(\.key)) } else { self.hiddenStale = Set(s.pending.filter { $0.stale(Date()) }.map(\.path)) }; self.publish() } }

    // MARK: round

    func tick() {
        if stopped { return }
        let now = Date()
        if wantFull || lastScan.map({ now.timeIntervalSince($0) > 600 }) ?? true { fullScan() }
        else {
            let c = changed; changed = []
            if !c.isEmpty { partialScan(c) }
            poll(); sweep()
        }
        network(now)
        if scanned { nameTick(now) }
        publish()
        // Progress objects belong to the main thread
        let folders = Set(files.values.lazy.filter { Engine.isPending($0) }.prefix(300).map(\.parent)).union(dirs.count < 60 ? Set(dirs.keys) : []).union([root])
        DispatchQueue.main.async { [weak self] in
            guard let self = self else { return }
            self.transfers.watch(folders)
            let l = self.transfers.read()
            self.q.async { self.setLive(l) }
        }
    }

    func setLive(_ l: [String: Transfers.Live], _ now: Date = Date()) {
        for (k, v) in live where l[k] == nil { held[k] = (v, now) }
        held = held.filter { l[$0.key] == nil && now.timeIntervalSince($0.value.at) < 120 }
        let news = Set(l.keys) != Set(live.keys)
        live = l
        if news && !stopped { publish() } // a start or an end shows at once
    }

    func publish() { let s = snapshot(); if let f = onChange { DispatchQueue.main.async { f(s) } } }

    static func isPending(_ r: Rec) -> Bool { !r.s.ignored && (r.s.downloading || r.s.uploading || (!r.s.uploaded && !r.s.inCloudOnly)) }

    /// Is this inside a folder that the app watches? (any thread)
    public func watches(_ p: String) -> Bool { roots().contains { FS.under(p, $0) } }

    /// Folders to look at: iCloud Drive, plus Desktop and Documents when macOS keeps them in iCloud
    func roots() -> [String] {
        guard root == Engine.defaultRoot else { return [root] }
        let home = NSHomeDirectory()
        return [root] + ["Desktop", "Documents"].filter { FS.info(root + "/" + $0)?.isLink ?? false }.map { home + "/" + $0 }
    }

    static func skip(_ n: String) -> Bool { (n.hasPrefix(".") && !n.hasSuffix(".icloud")) || n.hasPrefix("~$") || n.hasSuffix(".nosync") || n == "Icon\r" }

    /// Lists folders. covered: folders that were read. Folders that cannot be read keep their old entries.
    func walk(_ start: [String], deep: (String) -> Bool, files f: inout [String: Rec], dirs d: inout [String: Dir], covered: inout Set<String>) {
        var stack = start
        let now = Date()
        while let p = stack.popLast() {
            if stopped { return }
            guard let l = FS.list(p) else { continue }
            covered.insert(p)
            for var e in l where !Engine.skip(e.name) && !e.isLink {
                if e.name.hasPrefix(".") { e.placeholder = true // macOS 13 keeps ".name.icloud" in place of a file that is only in the cloud
                    e.name = String(e.name.dropFirst().dropLast(7)); e.dataless = true; e.size = 0
                }
                let path = p + "/" + e.name
                if e.isDir && !Names.isPackage(e.name) {
                    d[path] = Dir(path: path, parent: p, ino: e.ino)
                    if deep(path) && !e.dataless { stack.append(path) }
                    continue
                }
                // Asking iCloud is the slow part, so settled files that did not change are not asked again
                // (packages always are: their own date does not show changes deeper inside)
                let o = files[path]
                if let o = o, !e.isDir, o.e == e, Names.identical(o.e.name, e.name), o.s.settled { f[path] = o; continue }
                if scanned && o?.e != e { recheck[path] = now }
                // Waiting since: known, or on the first look the latest date the file has
                let since = o.map { Engine.isPending($0) ? $0.since : now } ?? (scanned ? now : Date(timeIntervalSince1970: min(max(e.mtime, e.ctime), now.timeIntervalSince1970)))
                f[path] = Rec(path: path, parent: p, e: e, s: status(path, e), since: since)
            }
        }
    }

    func fullScan() {
        if FS.list(root) == nil {
            let e = errno
            exists = e != ENOENT; access = false
            return
        }
        exists = true; access = true; wantFull = false; scanning = true
        if !scanned { publish() }
        changed = []
        let rs = roots(); scanRoots = rs; openStream(rs)
        var f: [String: Rec] = [:], d: [String: Dir] = [:], cov: Set<String> = []
        walk(rs, deep: { _ in true }, files: &f, dirs: &d, covered: &cov)
        apply(f, d, cov)
        scanning = false; scanned = true; lastScan = Date()
        sweepKeys = files.values.filter { $0.s.inCloudOnly }.map(\.path); sweepAt = 0
    }

    func partialScan(_ c: Set<String>) {
        var f: [String: Rec] = [:], d: [String: Dir] = [:], cov: Set<String> = []
        let rs = roots()
        let known = c.compactMap { p in rs.first { $0 == p } ?? dirs[p]?.path } // in the spelling of the disk
        // A change deep inside a package belongs to the package, which the list shows as one file
        for var p in c where dirs[p] == nil {
            while p.count > 1 && dirs[p] == nil && !rs.contains(p) { if let r = files[p] { recheck[r.path] = Date(); break }; p = FS.parent(p) }
        }
        walk(known, deep: { self.dirs[$0] == nil }, files: &f, dirs: &d, covered: &cov)
        apply(f, d, cov)
        lastScan = Date()
    }

    private func inside(_ p: String, _ dirs: Set<String>) -> Bool { dirs.contains { FS.under(p, $0) } }

    /// Compares what was read with what was known, and notes the differences
    func apply(_ f: [String: Rec], _ d: [String: Dir], _ cov: Set<String>) {
        let now = Date()
        // folders that vanished, with everything inside
        let goneDirs = Set(dirs.values.filter { cov.contains($0.parent) && d[$0.path] == nil }.map(\.path))
        let covers: (String) -> Bool = { cov.contains($0) || (!goneDirs.isEmpty && self.inside($0, goneDirs)) }
        let oldFiles = files.filter { covers($0.value.parent) }
        let oldDirs = dirs.filter { covers($0.value.parent) }

        if scanned {
            var lost: [UInt64: Rec] = [:], moved: Set<UInt64> = [], notes: [Activity] = []
            for r in oldFiles.values where f[r.path] == nil && r.e.ino != 0 { lost[r.e.ino] = r }
            var lostDirs: [UInt64: Dir] = [:]
            for x in oldDirs.values where d[x.path] == nil { lostDirs[x.ino] = x }
            var movedDirs: [String: String] = [:] // old → new
            for x in d.values where dirs[x.path] == nil { if let o = lostDirs[x.ino] { movedDirs[o.path] = x.path } }
            for (o, n) in movedDirs where movedDirs[FS.parent(o)] != FS.parent(n) { notes.append(Activity(time: now, kind: .renamed, path: n, detail: FS.name(o))) }
            for r in f.values {
                if let o = oldFiles[r.path] ?? files[r.path] {
                    if o.s.inCloudOnly && !r.s.inCloudOnly { notes.append(Activity(time: now, kind: .downloaded, path: r.path)) }
                    else if !o.s.inCloudOnly && r.s.inCloudOnly { notes.append(Activity(time: now, kind: .freedUp, path: r.path)) }
                    else if !r.s.inCloudOnly && (o.e.mtime != r.e.mtime || o.e.size != r.e.size) { notes.append(Activity(time: now, kind: .modified, path: r.path)) }
                    else if Engine.isPending(o) && !o.s.uploaded && r.s.settled { notes.append(Activity(time: now, kind: .uploaded, path: r.path)) }
                } else if let o = lost[r.e.ino] {
                    moved.insert(r.e.ino)
                    if movedDirs[o.parent] != r.parent { notes.append(Activity(time: now, kind: .renamed, path: r.path, detail: FS.name(o.path))) }
                } else {
                    notes.append(Activity(time: now, kind: r.s.uploaded && !r.s.uploading ? .addedCloud : .addedLocal, path: r.path))
                }
            }
            for r in lost.values where !moved.contains(r.e.ino) { notes.append(Activity(time: now, kind: .deleted, path: r.path)) }
            note(notes.sorted { $0.path < $1.path })
        }
        for k in oldFiles.keys { files[k] = nil }
        for k in oldDirs.keys { dirs[k] = nil }
        files.merge(f) { $1 }; dirs.merge(d) { $1 }

        for k in nameIssues.keys where covers(FS.parent(k)) { nameIssues[k] = nil }
        for r in f.values where !r.e.placeholder && Names.broken(FS.name(r.path)) && !guarded(r.path) { nameIssues[r.path] = false }
        for x in d.values where Names.broken(FS.name(x.path)) && !guarded(x.path) { nameIssues[x.path] = true }
        for (k, why) in nameBlocked where nameIssues[k] == nil || (why == "name.taken" && FS.info(Engine.fixed(k)).map { $0.ino == FS.info(k)?.ino } ?? true) { nameBlocked[k] = nil } // solved

        if !scanned && activities.isEmpty { // first start: show the latest files instead of an empty list
            note(files.values.filter { $0.s.settled && !$0.s.inCloudOnly && $0.e.mtime < now.timeIntervalSince1970 }.sorted { $0.e.mtime > $1.e.mtime }.prefix(30).reversed()
                .map { Activity(time: Date(timeIntervalSince1970: $0.e.mtime), kind: .synced, path: $0.path) })
        }
    }

    func guarded(_ p: String) -> Bool { Names.protected(p, root: scanRoots.first { FS.under(p, $0) } ?? root) }

    func note(_ n: [Activity]) {
        if n.contains(where: { $0.kind == .uploaded }) { lastUpload = Date() }
        let now = Date(); ownRenames = ownRenames.filter { now.timeIntervalSince($0.value) < 30 }
        let l = n.filter { !($0.kind != .nameFixed && ownRenames[$0.path] != nil) }
        if l.isEmpty { return }
        activities.insert(contentsOf: l.reversed(), at: 0)
        if activities.count > 1000 { activities.removeLast(activities.count - 1000) }
        saveActivities()
    }

    /// Files in transit are asked every round
    func poll() {
        let now = Date(); recheck = recheck.filter { now.timeIntervalSince($0.value) < 120 }
        if live.values.contains(where: \.upload) { lastUpload = now }
        update(files.values.lazy.filter { Engine.isPending($0) || $0.s.error != nil || $0.s.unsure }.prefix(300).map(\.path) + recheck.keys.prefix(300))
    }
    /// Downloads can start without any file event, so files in the cloud are asked in turn, within a small time budget
    func sweep() {
        let end = Date().addingTimeInterval(visible ? 0.1 : 0.015)
        var n = 0
        while n < sweepKeys.count && Date() < end {
            if sweepAt >= sweepKeys.count { sweepAt = 0 }
            update([sweepKeys[sweepAt]]); sweepAt += 1; n += 1
        }
    }
    func update(_ paths: [String]) {
        var notes: [Activity] = []
        for p in paths {
            guard var r = files[p] else { continue }
            var e = r.e
            if !e.placeholder { guard let x = FS.info(r.path) else { changed.insert(r.parent); continue }; e = x; e.name = r.e.name } // the spelling only changes through a scan
            var s = status(r.path, e)
            if s.unsure && Engine.isPending(r) { s = r.s } // no answer is no success
            if s == r.s && e == r.e { continue }
            let was = r
            if !Engine.isPending(was) { r.since = Date() }
            r.e = e; r.s = s; files[p] = r
            if was.s.inCloudOnly && !s.inCloudOnly { notes.append(Activity(time: Date(), kind: .downloaded, path: r.path)) }
            else if !was.s.uploaded && s.settled && !s.inCloudOnly { notes.append(Activity(time: Date(), kind: .uploaded, path: r.path)) }
            else if !was.s.inCloudOnly && s.inCloudOnly { notes.append(Activity(time: Date(), kind: .freedUp, path: r.path)) }
            else if !s.inCloudOnly && (e.mtime != was.e.mtime || e.size != was.e.size) { notes.append(Activity(time: Date(), kind: .modified, path: r.path)) }
        }
        note(notes)
    }

    func network(_ now: Date) {
        let n = FS.network(), dt = now.timeIntervalSince(netAt)
        if dt < 1 { return }
        var d = 0.0, u = 0.0
        for (k, v) in n { if let o = net[k] { d += Double(v.0 &- o.0); u += Double(v.1 &- o.1) } }
        if !net.isEmpty { netDown = d / dt; netUp = u / dt }
        net = n; netAt = now
    }

    // MARK: result

    func snapshot() -> Snapshot {
        var s = Snapshot(); let now = Date()
        s.root = root; s.activities = activities; s.rootExists = exists; s.access = access; s.scanned = scanned; s.scanning = scanning; s.lastScan = lastScan
        s.netDown = netDown; s.netUp = netUp; s.autoFix = autoFix; s.namesBusy = namesBusy; s.undoable = undoable
        s.nameIssues = openNames()
        var problems: [Problem] = nameBlocked.map { Problem(path: $0.key, reason: $0.value, why: "why.name") }
        for r in files.values {
            if r.s.inCloudOnly { s.cloudOnly += 1 } else { s.localCount += 1; s.localBytes += r.e.size }
            if let e = r.s.error { problems.append(Problem(path: r.path, reason: e, why: "why.other")) }
            var l = live.isEmpty ? nil : live[r.path] // looking up a split name is slow
            if l?.upload == false && r.s.settled && !r.s.inCloudOnly { l = nil } // already here
            if l == nil, !held.isEmpty, Engine.isPending(r), let h = held[r.path], h.live.upload == !r.s.downloading { // the last bytes are on their way: do not start again at zero
                l = h.live; if now.timeIntervalSince(h.at) > 3 { l!.speed = 0 }
            }
            if Engine.isPending(r) || l != nil {
                let up = l?.upload ?? !r.s.downloading
                s.pending.append(Pending(path: r.path, size: l.map { max($0.size, r.e.size) } ?? r.e.size, upload: up, since: r.since, fraction: l?.fraction ?? -1, speed: l?.speed ?? 0, active: l != nil || r.s.uploading || r.s.downloading))
                s.pending[s.pending.count - 1].alive = lastUpload
            }
        }
        s.problems = problems.filter { !ignored.contains($0.key) }.sorted { $0.path < $1.path }
        s.ignored = problems.count - s.problems.count
        s.pending.sort { ($0.active ? 0 : 1, $1.since) < ($1.active ? 0 : 1, $0.since) }
        if let h = hiddenProblems { if Set(s.problems.map(\.key)).isSubset(of: h) { s.problemsHidden = true } else { hiddenProblems = nil } }
        if let h = hiddenStale { if Set(s.pending.filter { $0.stale(now) }.map(\.path)).isSubset(of: h) { s.staleHidden = true } else { hiddenStale = nil } }
        return s
    }

    deinit { closeStream() }

    // MARK: file events

    final class Link { weak var engine: Engine?; init(engine: Engine) { self.engine = engine } }

    func openStream(_ paths: [String]) {
        if paths == streamRoots && stream != nil { return }
        closeStream(); streamRoots = paths
        let link = Link(engine: self); links.append(link) // an event may still be on its way when the engine is gone
        var ctx = FSEventStreamContext(version: 0, info: Unmanaged.passUnretained(link).toOpaque(), retain: nil, release: nil, copyDescription: nil)
        let cb: FSEventStreamCallback = { _, info, n, paths, flags, _ in
            guard let me = Unmanaged<Link>.fromOpaque(info!).takeUnretainedValue().engine else { return }
            let list = unsafeBitCast(paths, to: NSArray.self) as! [String]
            for i in 0..<n {
                if flags[i] & UInt32(kFSEventStreamEventFlagMustScanSubDirs | kFSEventStreamEventFlagRootChanged) != 0 { me.wantFull = true }
                me.changed.insert(list[i].hasSuffix("/") ? String(list[i].dropLast()) : list[i])
            }
        }
        // Without the "file events" flag macOS reports the folder that changed, which is what is scanned anyway
        guard let s = FSEventStreamCreate(nil, cb, &ctx, paths as CFArray, FSEventStreamEventId(kFSEventStreamEventIdSinceNow), 1, UInt32(kFSEventStreamCreateFlagUseCFTypes | kFSEventStreamCreateFlagWatchRoot)) else { return }
        FSEventStreamSetDispatchQueue(s, q)
        if FSEventStreamStart(s) { stream = s } else { FSEventStreamInvalidate(s); FSEventStreamRelease(s) }
    }
    func closeStream() { if let s = stream { FSEventStreamStop(s); FSEventStreamInvalidate(s); FSEventStreamRelease(s); stream = nil } }
}
