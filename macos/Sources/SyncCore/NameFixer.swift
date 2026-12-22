// Repairs split file names inside iCloud Drive.
// Rule: never touch an item that is still syncing or that was just saved, never overwrite, one at a time.
import Foundation

struct NameFix {
    var run: Double, from: String, to: String
    init(run: Double, from: String, to: String) { self.run = run; self.from = from; self.to = to }
    init?(_ line: String) { let p = line.components(separatedBy: "\t"); guard p.count == 3, let t = Double(p[0]) else { return nil }; self.init(run: t, from: p[1], to: p[2]) }
    var line: String { "\(run)\t\(from)\t\(to)" }
}

extension Engine {
    enum Check { case go, wait, blocked(String), gone }

    static func fixed(_ p: String) -> String { FS.parent(p) + "/" + Names.compose(FS.name(p)) }

    func check(_ path: String, dir: Bool, now: Date) -> Check {
        guard let e = FS.info(path), e.isDir == dir || files[path] != nil, let real = FS.spelling(path), Names.identical(real, FS.name(path)) else { return .gone }
        let to = Engine.fixed(path)
        if let x = FS.info(to), x.ino != e.ino { return .blocked("name.taken") }
        // The split name came back twice: stop, so that two devices never fight over it
        if history.filter({ Names.identical($0.from, path) && now.timeIntervalSince1970 - $0.run < 7 * 86400 }).count >= 2 { return .blocked("name.returns") }
        if live[path] != nil || !status(path, e).settled { return .wait }
        let age = Date().timeIntervalSince1970 - e.mtime // from now, not from the start of a long run
        if !dir && age >= 0 && age < settleSeconds { return .wait }
        if dir {
            if files.values.contains(where: { FS.under($0.path, path) && Engine.isPending($0) }) { return .wait }
            if nameIssues.keys.contains(where: { $0 != path && FS.under($0, path) && nameBlocked[$0] == nil }) { return .wait } // inside first
        }
        return .go
    }

    func nameTick(_ now: Date) {
        if !autoFix || namesBusy || now < nextNameFix || openNames().isEmpty { return }
        nextNameFix = now.addingTimeInterval(30)
        fixNames(nil)
    }

    /// One run takes this many names: each waits for iCloud, and undo covers a whole run
    public static let batch = 500

    /// Repairs the known names in the background, deepest first. done(fixed, waiting, blocked) on the main thread
    public func fixNames(_ done: ((Int, Int, Int) -> Void)?) {
        q.async {
            if self.namesBusy { return }
            self.namesBusy = true
            let run = Date()
            let list = self.nameIssues.sorted { ($0.key.filter { $0 == "/" }.count, $1.value ? 1 : 0, $0.key) > ($1.key.filter { $0 == "/" }.count, $0.value ? 1 : 0, $1.key) }.filter { self.nameBlocked[$0.key] == nil || self.nameIssues.count <= Engine.batch }.prefix(Engine.batch).map { ($0.key, $0.value) }
            self.publish()
            self.fixNext(list, 0, run, (0, 0, 0)) { r in
                self.namesBusy = false; self.publish()
                if let d = done { DispatchQueue.main.async { d(r.0, r.1, r.2) } }
            }
        }
    }

    private func fixNext(_ list: [(String, Bool)], _ i: Int, _ run: Date, _ sum: (Int, Int, Int), _ end: @escaping ((Int, Int, Int)) -> Void) {
        var r = sum
        if stopped || i >= list.count { end(r); return }
        let (path, dir) = list[i]
        func next(after s: Double = 0) { if s == 0 { q.async { self.fixNext(list, i + 1, run, r, end) } } else { q.asyncAfter(deadline: .now() + s) { self.fixNext(list, i + 1, run, r, end) } } }
        switch check(path, dir: dir, now: run) {
        case .gone: nameIssues[path] = nil; nameBlocked[path] = nil; changed.insert(FS.parent(path)); next(); return
        case .blocked(let why): nameBlocked[path] = why; r.2 += 1; next(); return
        case .wait: nameBlocked[path] = nil; r.1 += 1; next(); return
        case .go: nameBlocked[path] = nil
        }
        let to = Engine.fixed(path), fix = NameFix(run: run.timeIntervalSince1970, from: path, to: to)
        // Recorded before the rename, so the guard also holds if the app is closed right here
        history.append(fix); saveHistory()
        let err = Engine.move(path, to)
        if err != 0 {
            history.removeLast(); saveHistory()
            if err == EEXIST || err == ENOTSUP { nameBlocked[path] = err == EEXIST ? "name.taken" : "name.returns"; r.2 += 1 } else { r.1 += 1 }
            next(); return
        }
        r.0 += 1
        nameIssues[path] = nil; ownRenames[to] = Date()
        if var f = files[path] { files[path] = nil; f.path = to; f.e.name = FS.name(to); files[to] = f }
        if let d = dirs[path] {
            dirs[path] = nil; dirs[to] = Dir(path: to, parent: d.parent, ino: d.ino)
            // The keys below stay valid, because Swift and APFS treat both spellings as equal; the scan refreshes them
            changed.insert(FS.parent(path)); changed.insert(to)
        }
        note([Activity(time: Date(), kind: .nameFixed, path: to)])
        confirm(to, until: Date().addingTimeInterval(confirmSeconds), good: 0) { ok in
            if ok { self.fixNext(list, i + 1, run, r, end) } else { self.nextNameFix = Date().addingTimeInterval(600); r.1 += list.count - i - 1; end(r) }
        }
    }

    /// Waits until iCloud has taken the rename before the next one starts
    private func confirm(_ path: String, until: Date, good: Int, _ done: @escaping (Bool) -> Void) {
        q.asyncAfter(deadline: .now() + 0.4) {
            guard !self.stopped, Date() < until, let e = FS.info(path) else { done(false); return }
            let g = self.status(path, e).settled ? good + 1 : 0
            if g >= 3 { done(true) } else { self.confirm(path, until: until, good: g, done) }
        }
    }

    /// Coordinated, so that iCloud and apps that have the file open follow the new name
    static func move(_ from: String, _ to: String) -> Int32 {
        var err: Int32 = EBUSY, problem: NSError?
        let c = NSFileCoordinator(), a = Cloud.url(from), b = Cloud.url(to)
        // Gives up after ten seconds if another program holds the file
        let give = DispatchWorkItem { c.cancel() }
        DispatchQueue.global().asyncAfter(deadline: .now() + 10, execute: give)
        c.coordinate(writingItemAt: a, options: .forMoving, error: &problem) { _ in
            err = FS.respell(from, to: to)
            if err == 0 { c.item(at: a, didMoveTo: b) }
        }
        give.cancel()
        return err
    }

    func saveHistory() { if history.count > 5000 { history.removeFirst(history.count - 5000) }; save("names.tsv", history.map(\.line)) }
    var undoable: Int { history.last.map { l in history.filter { $0.run == l.run }.count } ?? 0 }

    /// Puts the names of the last run back, newest first and one at a time. What fails stays in the list and can be tried again
    public func undoNames(_ done: @escaping (Int) -> Void) {
        q.async {
            guard !self.namesBusy, let l = self.history.last else { DispatchQueue.main.async { done(0) }; return }
            self.autoFix = false; self.namesBusy = true; self.publish()
            self.undoNext(self.history.filter { $0.run == l.run }.reversed(), 0) { n in
                self.namesBusy = false; self.saveHistory(); self.wantFull = true; self.tick()
                DispatchQueue.main.async { done(n) }
            }
        }
    }
    private func undoNext(_ l: [NameFix], _ n: Int, _ end: @escaping (Int) -> Void) {
        guard let f = l.first, !stopped else { end(n); return }
        let rest = Array(l.dropFirst())
        func next(_ n: Int) { q.async { self.undoNext(rest, n, end) } }
        let e = FS.info(f.to)
        if let e = e, !status(f.to, e).settled || Engine.move(f.to, f.from) != 0 { next(n); return }
        history.removeAll { $0.run == f.run && Names.identical($0.from, f.from) }; saveHistory()
        if e == nil { next(n); return } // deleted or moved meanwhile
        ownRenames[f.from] = Date()
        confirm(f.from, until: Date().addingTimeInterval(confirmSeconds), good: 0) { ok in if ok { next(n + 1) } else { end(n + 1) } }
    }
}
