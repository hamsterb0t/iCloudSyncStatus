import XCTest
@testable import SyncCore

/// Stands in for iCloud: each path has a status, everything else is synced
final class FakeCloud {
    let lock = NSLock(); var map: [String: ItemStatus] = [:]
    subscript(p: String) -> ItemStatus? { get { lock.lock(); defer { lock.unlock() }; return map[p] } set { lock.lock(); map[p] = newValue; lock.unlock() } }
    func status(_ p: String, _ e: Entry) -> ItemStatus { self[p] ?? ItemStatus() }
}

final class SyncCoreTests: XCTestCase {
    var tmp = "", root = "", data = URL(fileURLWithPath: "/"), cloud = FakeCloud()
    func D(_ s: String) -> String { s.decomposedStringWithCanonicalMapping }

    override func setUp() {
        L.folder = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("../../../locales").standardized
        L.use("en")
        let t = NSTemporaryDirectory() + "sync-" + UUID().uuidString
        mkdir(t, 0o755); var b = [CChar](repeating: 0, count: Int(PATH_MAX)); realpath(t, &b); tmp = String(cString: b)
        root = tmp + "/root"; mkdir(root, 0o755); data = URL(fileURLWithPath: tmp + "/data"); cloud = FakeCloud()
    }
    override func tearDown() { try? FileManager.default.removeItem(atPath: tmp) }

    func put(_ p: String, _ text: String = "x", old: Bool = true) {
        let f = fopen(p, "w")!; fputs(text, f); fclose(f)
        if old { var t = [timeval(tv_sec: time(nil) - 100, tv_usec: 0), timeval(tv_sec: time(nil) - 100, tv_usec: 0)]; utimes(p, &t) }
    }
    func read(_ p: String) -> String { (try? String(contentsOfFile: p, encoding: .utf8)) ?? "?" }
    func names(_ d: String) -> [String] { (FS.list(d) ?? []).map(\.name).sorted() }
    func has(_ d: String, _ n: String) -> Bool { names(d).contains { Names.identical($0, n) } }
    func engine() -> Engine { let e = Engine(root: root, dataDir: data); e.status = { [cloud] in cloud.status($0, $1) }; e.confirmSeconds = 5; return e }
    func fix(_ e: Engine) -> [Int] { let x = expectation(description: "fix"); var r: [Int] = []; e.fixNames { r = [$0, $1, $2]; x.fulfill() }; wait(for: [x], timeout: 40); return r }
    func undo(_ e: Engine) -> Int { let x = expectation(description: "undo"); var r = 0; e.undoNames { r = $0; x.fulfill() }; wait(for: [x], timeout: 20); return r }

    func testCompose() {
        for s in ["한글 파일명.txt", "각닭값 뷁 쐛.hwp", "Résumé Ünïcode.pdf", "ガギグゲゴ パピプ.png", "Tiếng Việt.doc"] {
            XCTAssertTrue(Names.identical(Names.compose(D(s)), s), s); XCTAssertTrue(Names.broken(D(s))); XCTAssertFalse(Names.broken(s))
        }
        XCTAssertTrue(Names.identical(Names.compose("가\u{11a8}"), "각"))
        for s in ["\u{F90A}\u{FA0C}.txt", "ㅋㅋㅋ ㅎ.txt", "\u{1112}\u{119E}.txt", "\u{212A}.txt", "👨‍👩‍👧 ❤️.png", "", "plain.txt", "\u{0301}"] { XCTAssertTrue(Names.identical(Names.compose(s), s), s) }
        for v in stride(from: UInt32(0xAC00), through: 0xD7A3, by: 1) { let s = String(Unicode.Scalar(v)!); if !Names.identical(Names.compose(D(s)), s) { XCTFail("syllable \(v)"); break } }
        XCTAssertTrue(Names.protected("/r/a.pages/Data/x", root: "/r") && Names.protected("/r/.git/x", root: "/r") && Names.protected("/r/node_modules/x", root: "/r"))
        XCTAssertFalse(Names.protected("/r/a.pages", root: "/r") || Names.protected("/r/d/a.txt", root: "/r"))
    }

    func testLocales() {
        XCTAssertGreaterThan(L.load("en").count, 200)
        for c in L.codes { XCTAssertGreaterThan(L.load(c).count, 200, c); L.use(c); XCTAssertFalse(L.t("st.ok").hasPrefix("st."), c); XCTAssertFalse(L.t("st.noAccess").hasPrefix("st."), c); XCTAssertFalse(L.t("menu.download").hasPrefix("menu."), c); XCTAssertFalse(L.t("up.active").hasPrefix("up."), c) }
        L.use("en")
        XCTAssertEqual(L.n("st.down", 1), "Downloading 1 file"); XCTAssertEqual(L.t("kind.renamedFrom", "a{0}{1}"), "Renamed from a{0}{1}"); XCTAssertEqual(L.t("foot.folder"), "Open folder")
        XCTAssertEqual(L.fromSystem(["zh-Hant-TW"]), "zh-Hant"); XCTAssertEqual(L.fromSystem(["zh-Hans-CN"]), "zh-Hans"); XCTAssertEqual(L.fromSystem(["pt-PT"]), "pt-BR"); XCTAssertEqual(L.fromSystem(["ru-RU", "ko-KR"]), "ko"); XCTAssertEqual(L.fromSystem([]), "en")
        XCTAssertEqual(L.size(1_500_000_000), "1.5 GB")
    }

    /// The whole Mac repair depends on this: does the disk keep the new spelling, with the same file behind it?
    func testRespellOnThisDisk() throws {
        let a = root + "/" + D("한글 파일.txt"), b = root + "/한글 파일.txt"
        put(a, "content"); XCTAssertTrue(Names.broken(names(root)[0]), "the test starts with a split name")
        let ino = FS.info(a)!.ino
        XCTAssertEqual(FS.respell(a, to: b), 0)
        XCTAssertTrue(has(root, "한글 파일.txt")); XCTAssertEqual(names(root).count, 1); XCTAssertEqual(FS.info(b)!.ino, ino); XCTAssertEqual(read(b), "content")
        let d = root + "/" + D("폴더"); mkdir(d, 0o755); put(d + "/1.txt")
        XCTAssertEqual(FS.respell(d, to: root + "/폴더"), 0); XCTAssertTrue(has(root, "폴더")); XCTAssertEqual(read(root + "/폴더/1.txt"), "x")
        put(root + "/x.txt", "1"); put(root + "/y.txt", "2")
        XCTAssertEqual(FS.respell(root + "/x.txt", to: root + "/y.txt"), EEXIST); XCTAssertEqual(read(root + "/y.txt"), "2")
    }

    func testFixFolder() {
        let d = root + "/" + D("가방"); mkdir(d, 0o755); put(d + "/" + D("나무.txt"), "n"); mkdir(d + "/a.pages", 0o755); put(d + "/a.pages/" + D("속.txt"))
        let r = Names.fixFolder(root); XCTAssertEqual(r.0, 2); XCTAssertEqual(r.1, 0)
        XCTAssertTrue(has(root, "가방") && has(root + "/가방", "나무.txt") && has(root + "/가방/a.pages", D("속.txt"))); XCTAssertEqual(read(root + "/가방/나무.txt"), "n")
    }

    func testActivityAndState() {
        put(root + "/old.txt"); let e = engine()
        var s = e.step(); XCTAssertEqual(s.state, .ok); XCTAssertEqual(s.activities.map(\.kind), [.synced])
        put(root + "/new.txt", old: false); cloud[root + "/new.txt"] = ItemStatus(uploaded: false)
        s = e.step(full: true); XCTAssertEqual(s.state, .syncing); XCTAssertEqual(s.pending.count, 1); XCTAssertEqual(s.activities[0].kind, .addedLocal)
        cloud[root + "/new.txt"] = nil; s = e.step(); XCTAssertEqual(s.state, .ok); XCTAssertEqual(s.activities[0].kind, .uploaded)
        rename(root + "/old.txt", root + "/moved.txt"); s = e.step(full: true); XCTAssertEqual(s.activities[0].kind, .renamed); XCTAssertEqual(s.activities[0].detail, "old.txt")
        cloud[root + "/moved.txt"] = ItemStatus(inCloudOnly: true); s = e.step(); // settled files are not asked again until they change
        put(root + "/moved.txt", "longer"); s = e.step(full: true); XCTAssertEqual(s.activities[0].kind, .freedUp); XCTAssertEqual(s.cloudOnly, 1)
        cloud[root + "/moved.txt"] = nil; s = e.step(); XCTAssertEqual(s.activities[0].kind, .downloaded, "found by the sweep")
        unlink(root + "/moved.txt"); s = e.step(full: true); XCTAssertEqual(s.activities[0].kind, .deleted)
        cloud[root + "/new.txt"] = ItemStatus(uploaded: false, error: "full"); put(root + "/new.txt", "changed"); s = e.step(full: true); XCTAssertEqual(s.state, .error); XCTAssertEqual(s.problems[0].reason, "full")
        e.dismissWarning(); s = e.step(); XCTAssertNotEqual(s.state, .error)
        mkdir(root + "/A", 0o755); mkdir(root + "/A/B", 0o755); put(root + "/A/B/1.txt"); s = e.step(full: true); let n = s.activities.count
        rename(root + "/A", root + "/C"); s = e.step(full: true); XCTAssertEqual(s.activities.count, n + 1, "one line for a moved folder"); XCTAssertEqual(s.activities[0].path, root + "/C")
        e.stop()
        XCTAssertEqual(engine().step().activities.count, n + 1, "kept after a restart")
    }

    func testFileEvents() {
        mkdir(root + "/sub", 0o755); let e = engine(); _ = e.step(); let x = expectation(description: "event"); x.assertForOverFulfill = false
        e.onChange = { if $0.activities.contains(where: { $0.path.hasSuffix("sub/deep/f.txt") && $0.kind == .addedCloud }) { x.fulfill() } }
        e.start(); Thread.sleep(forTimeInterval: 0.5)
        mkdir(root + "/sub/deep", 0o755); put(root + "/sub/deep/f.txt"); wait(for: [x], timeout: 15); e.stop()
    }

    func testNoFolder() { let e = Engine(root: tmp + "/none", dataDir: data); XCTAssertEqual(e.step().state, .noFolder); mkdir(tmp + "/none", 0o000); XCTAssertEqual(e.step().state, .noAccess); chmod(tmp + "/none", 0o755); XCTAssertEqual(e.step().state, .ok); e.stop() }

    func testNameRepair() {
        let d = root + "/" + D("폴더"); mkdir(d, 0o755); put(d + "/" + D("하나.txt"), "one"); put(root + "/" + D("둘.txt"), "two"); put(root + "/" + D("방금.txt"), old: false)
        cloud[root + "/둘.txt"] = ItemStatus(uploaded: false) // still uploading
        var e = engine(); XCTAssertEqual(e.step().nameIssues.count, 4)
        XCTAssertEqual(fix(e), [2, 2, 0])
        XCTAssertTrue(has(root, "폴더") && has(root + "/폴더", "하나.txt")); XCTAssertEqual(read(root + "/폴더/하나.txt"), "one")
        XCTAssertTrue(has(root, D("둘.txt")) && has(root, D("방금.txt")), "syncing and new files wait")
        var s = e.step(full: true); XCTAssertEqual(s.nameIssues.count, 2); XCTAssertEqual(Set(s.activities.prefix(2).map(\.kind)), [.nameFixed]); XCTAssertFalse(s.activities.contains { $0.kind == .renamed || $0.kind == .deleted })
        XCTAssertEqual(s.undoable, 2); XCTAssertEqual(undo(e), 2); XCTAssertTrue(has(root, D("폴더")) && has(root + "/폴더", D("하나.txt")))
        cloud[root + "/둘.txt"] = nil; e.settleSeconds = 0; _ = e.step(full: true); XCTAssertEqual(fix(e), [4, 0, 0]); s = e.step(full: true); XCTAssertTrue(s.nameIssues.isEmpty)
        // another device restores the split name: tried twice, then left alone, also after a restart
        let a = root + "/둘.txt", b = root + "/" + D("둘.txt")
        XCTAssertEqual(rename(a, b), 0); XCTAssertEqual(e.step(full: true).nameIssues.count, 1); XCTAssertEqual(fix(e), [1, 0, 0])
        rename(a, b); _ = e.step(full: true); XCTAssertEqual(fix(e), [0, 0, 1]); XCTAssertTrue(has(root, D("둘.txt"))); e.stop()
        e = engine(); _ = e.step(); XCTAssertEqual(fix(e), [0, 0, 1]); XCTAssertEqual(e.step().problems.count, 1); e.stop()
    }

    func testStopsWhenCloudIsBehind() {
        for n in ["가.txt", "나.txt"] { put(root + "/" + D(n)) }
        let e = engine(); e.confirmSeconds = 2; var asked = 0; let l = NSLock()
        e.status = { p, x in l.lock(); defer { l.unlock() }; asked += 1; return ItemStatus(uploaded: Names.broken(x.name)) } // a repaired name is never confirmed
        _ = e.step(); XCTAssertEqual(fix(e), [1, 1, 0]); XCTAssertEqual(names(root).filter { Names.broken($0) }.count, 1); e.stop()
    }

    func testStaleOnlyWhenNothingMoves() {
        put(root + "/a.txt"); put(root + "/b.txt"); let e = engine(); _ = e.step()
        cloud[root + "/a.txt"] = ItemStatus(uploaded: false); put(root + "/a.txt", "edited, but the date is old")
        var s = e.step(full: true); XCTAssertEqual(s.state, .syncing, "an edited file waits from now on, not since its old date"); XCTAssertEqual(s.transfer(upload: true).stale, 0)
        cloud[root + "/a.txt"] = ItemStatus(unsure: true); s = e.step(); XCTAssertEqual(s.pending.count, 1, "no answer is no success")
        cloud[root + "/a.txt"] = nil; s = e.step(); XCTAssertTrue(s.pending.isEmpty); XCTAssertEqual(s.activities[0].kind, .uploaded)
        let old = Date(timeIntervalSinceNow: -4000)
        XCTAssertTrue(Pending(path: "x", size: 1, upload: true, since: old).stale(Date())); XCTAssertFalse(Pending(path: "x", size: 5_000_000_000, upload: true, since: old).stale(Date()))
        var p = Pending(path: "x", size: 1, upload: true, since: old); p.alive = Date(); XCTAssertFalse(p.stale(Date())); e.stop()
    }

    func testProgressDoesNotJumpBack() {
        put(root + "/a.bin", String(repeating: "x", count: 1000)); let e = engine(); _ = e.step(); let p = root + "/a.bin"
        cloud[p] = ItemStatus(uploaded: false, uploading: true); put(p, String(repeating: "y", count: 1001)); _ = e.step(full: true)
        e.q.sync { e.setLive([p: Transfers.Live(fraction: 0.95, speed: 100, upload: true, size: 1001)]) }
        XCTAssertLessThan(e.step().transfer(upload: true).remaining, 60); e.q.sync { e.setLive([:]) }
        XCTAssertLessThan(e.step().transfer(upload: true).remaining, 60, "still waiting for the confirmation")
        cloud[p] = nil; XCTAssertTrue(e.step().pending.isEmpty)
        e.q.sync { e.setLive([p: Transfers.Live(fraction: 0, speed: 0, upload: false, size: 1001)]) }; XCTAssertTrue(e.step().pending.isEmpty, "a finished download is not listed"); e.stop()
    }

    func testNameListFollowsChanges() {
        let e = engine(); e.q.sync {
            e.nameIssues = ["/b": false, "/a": false, "/c": true]; XCTAssertEqual(e.openNames(), ["/a", "/b", "/c"])
            e.nameBlocked["/b"] = "name.taken"; XCTAssertEqual(e.openNames(), ["/a", "/c"]); e.nameIssues["/a"] = nil; XCTAssertEqual(e.openNames(), ["/c"])
            e.nameBlocked = [:]; XCTAssertEqual(e.openNames(), ["/b", "/c"])
        }; e.stop()
    }

    func testIdleIsCheapWithManySplitNames() {
        let e = engine(); e.q.sync {
            for i in 0..<20_000 { e.nameIssues[(root + "/폴더/파일 이름 \(i).txt").decomposedStringWithCanonicalMapping] = false }
            _ = e.snapshot(); let t = Date(); for _ in 0..<10 { _ = e.snapshot() }
            XCTAssertLessThan(Date().timeIntervalSince(t), 0.2)
        }; e.stop()
    }

    func testPackageChanges() {
        mkdir(root + "/song.logicx", 0o755); mkdir(root + "/song.logicx/Media", 0o755); put(root + "/song.logicx/Media/1.wav"); let e = engine(); XCTAssertEqual(e.step().localCount, 1)
        cloud[root + "/song.logicx"] = ItemStatus(uploaded: false); XCTAssertEqual(e.step(full: true).pending.count, 1); cloud[root + "/song.logicx"] = nil; _ = e.step()
        cloud[root + "/song.logicx"] = ItemStatus(uploaded: false); e.q.sync { e.changed = [root + "/song.logicx/Media"] }; XCTAssertEqual(e.step().pending.count, 1, "a change deep inside is noticed"); e.stop()
    }

    func testSolvedNameProblemDisappears() {
        let a = root + "/" + D("셋.txt"), b = root + "/셋.txt"; put(a); let e = engine(); _ = e.step(); XCTAssertEqual(fix(e), [1, 0, 0])
        for _ in 0..<2 { rename(b, a); _ = e.step(full: true); _ = fix(e) }
        XCTAssertEqual(e.step().problems.map(\.reason), ["name.returns"]); unlink(a); XCTAssertTrue(e.step(full: true).problems.isEmpty); e.stop()
    }

    func testAutomaticRepair() {
        put(root + "/" + D("자동.txt")); let e = engine(); e.setAutoFix(true); e.start(); let end = Date().addingTimeInterval(12)
        while !has(root, "자동.txt") && Date() < end { Thread.sleep(forTimeInterval: 0.2) }
        XCTAssertTrue(has(root, "자동.txt")); e.stop()
    }
}
