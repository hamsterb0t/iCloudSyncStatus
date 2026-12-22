// Pictures for the README, with invented files: iCloudSyncStatus --render <folder> [--lang ko] [--theme dark]
import AppKit
import SwiftUI
import SyncCore

enum Demo {
    static let root = "/Users/me/iCloud Drive"
    static func scene(_ name: String) -> Snapshot {
        let n = Date(), ko = L.code == "ko"
        let docs = root + (ko ? "/문서" : "/Documents"), photos = root + (ko ? "/여행 사진" : "/Travel photos"), work = root + (ko ? "/프로젝트" : "/Projects")
        func f(_ a: String, _ b: String) -> String { ko ? a : b }
        func ago(_ m: Double) -> Date { n.addingTimeInterval(-m * 60) }
        var s = Snapshot()
        s.root = root; s.scanned = true; s.lastScan = n; s.localCount = 4218; s.cloudOnly = 11875; s.localBytes = 38_400_000_000; s.autoFix = true
        s.activities = [
            Activity(time: ago(0.2), kind: .uploaded, path: docs + "/" + f("발표 자료.key", "Presentation.key")),
            Activity(time: ago(2), kind: .downloaded, path: photos + "/IMG_2041.heic"),
            Activity(time: ago(6), kind: .nameFixed, path: docs + "/" + f("회의록 3월.docx", "Résumé.docx")),
            Activity(time: ago(14), kind: .addedLocal, path: work + "/" + f("예산안.xlsx", "Budget.xlsx")),
            Activity(time: ago(41), kind: .modified, path: work + "/" + f("일정표.numbers", "Schedule.numbers")),
            Activity(time: ago(95), kind: .renamed, path: photos + "/" + f("제주 바다.mov", "Beach.mov"), detail: "IMG_1990.mov"),
            Activity(time: ago(180), kind: .freedUp, path: photos + "/" + f("가족 모임.mp4", "Family.mp4")),
            Activity(time: ago(1500), kind: .deleted, path: docs + "/" + f("초안.txt", "Draft.txt")),
        ]
        switch name {
        case "pending":
            s.pending = [
                Pending(path: photos + "/" + f("가족 모임.mp4", "Family.mp4"), size: 1_240_000_000, upload: false, since: ago(1), fraction: 0.62, speed: 34_200_000, active: true),
                Pending(path: work + "/" + f("디자인 시안.psd", "Design draft.psd"), size: 412_000_000, upload: true, since: ago(1), fraction: 0.35, speed: 8_600_000, active: true),
                Pending(path: docs + "/" + f("강의 녹음.m4a", "Lecture recording.m4a"), size: 84_000_000, upload: true, since: ago(4)),
                Pending(path: docs + "/" + f("스캔 모음.pdf", "Scans.pdf"), size: 58_000_000, upload: false, since: ago(4)),
            ]
            s.netDown = 35_100_000; s.netUp = 9_000_000
        case "problems":
            s.problems = [
                Problem(path: photos + "/" + f("졸업 앨범.zip", "Yearbook.zip"), reason: f("iCloud 저장 공간이 부족합니다.", "Your iCloud storage is full."), why: "why.other"),
                Problem(path: docs + "/" + f("회의록.pdf", "Meeting.pdf"), reason: L.t("name.taken"), why: "why.name"),
            ]
        case "names": s.autoFix = false; s.nameIssues = (1...14).map { docs + "/\($0)" }
        default: break
        }
        return s
    }

    static func render(to dir: String, lang: String, dark: Bool) {
        try? FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
        let m = Model(engine: nil)
        m.language = lang; m.theme = dark ? "dark" : "light"; m.notify = true; m.autoFix = true
        let tag = "-\(dark ? "dark" : "light")-\(lang)"
        for (i, n) in ["activity", "pending", "problems", "names"].enumerated() { m.snap = scene(n); m.tab = i % 3; shot(Flyout(model: m), dir + "/mac-" + n + tag + ".png") }
        m.snap = scene("names"); m.autoFix = true
        shot(SettingsView(model: m), dir + "/mac-settings" + tag + ".png")
    }
    static func shot<V: View>(_ v: V, _ file: String) {
        let h = NSHostingView(rootView: v.environment(\.controlActiveState, .key)), w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 400, height: 640), styleMask: [.borderless], backing: .buffered, defer: false)
        w.contentView = h; w.setContentSize(h.fittingSize); w.appearance = NSApp.appearance; w.orderFront(nil)
        RunLoop.main.run(until: Date().addingTimeInterval(0.8))
        // Twice the size, also on a machine without a Retina screen
        let b = h.bounds
        guard let r = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(b.width * 2), pixelsHigh: Int(b.height * 2), bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0) else { return }
        r.size = b.size; h.cacheDisplay(in: b, to: r)
        do { try r.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: file)); print("wrote", file, Int(b.width), Int(b.height)) } catch { print("failed", file, error) }
        w.orderOut(nil)
    }
}
