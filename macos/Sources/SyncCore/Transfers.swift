// Live progress of single files. macOS publishes it for the Finder; any app may listen.
import Foundation

public final class Transfers { // main thread only
    public struct Live: Equatable { public var fraction: Double, speed: Double, upload: Bool, size: Int64 }
    final class Item { let progress: Progress, folder: String; var samples: [(Date, Double)] = [], speed = 0.0; init(_ p: Progress, _ f: String) { progress = p; folder = f } }
    var subs: [String: Any] = [:], items: [UUID: Item] = [:]
    public init() {}

    /// Listen for everything directly inside these folders
    public func watch(_ folders: Set<String>) {
        for (f, s) in subs where !folders.contains(f) { Progress.removeSubscriber(s); subs[f] = nil }
        for f in folders where subs[f] == nil {
            subs[f] = Progress.addSubscriber(forFileURL: Cloud.url(f)) { [weak self] p in
                // The path and the kind of operation arrive a moment later, so they are read in read()
                let id = UUID(); self?.items[id] = Item(p, f)
                return { [weak self] in self?.items[id] = nil }
            }
        }
    }

    // Depending on how it was published, a value is in the property or only in userInfo
    static func url(_ p: Progress) -> URL? { p.fileURL ?? p.userInfo[.fileURLKey] as? URL }
    static func kind(_ p: Progress) -> Progress.FileOperationKind? {
        p.fileOperationKind ?? p.userInfo[.fileOperationKindKey] as? Progress.FileOperationKind ?? (p.userInfo[.fileOperationKindKey] as? String).map { Progress.FileOperationKind(rawValue: $0) }
    }

    /// For --log
    public var raw: String { items.values.map { "\($0.folder) <- \(Transfers.url($0.progress)?.path ?? "?") \(Transfers.kind($0.progress)?.rawValue ?? "?") \($0.progress.userInfo.keys.map(\.rawValue)) \($0.progress.completedUnitCount)/\($0.progress.totalUnitCount)" }.joined(separator: ", ") }

    public func read(_ now: Date = Date()) -> [String: Live] {
        var out: [String: Live] = [:]
        for i in items.values {
            let p = i.progress
            guard !p.isFinished, !p.isCancelled, let u = Transfers.url(p), let kind = Transfers.kind(p), kind == .uploading || kind == .downloading else { continue }
            // macOS may spell the way to the folder differently (/var, /private/var), so the folder is taken as it was asked for
            let path = u.lastPathComponent == FS.name(i.folder) ? i.folder : i.folder + "/" + u.lastPathComponent
            let bytes = p.kind == .file && p.totalUnitCount > 0
            let size = bytes ? p.totalUnitCount : 0, done = bytes ? Double(p.completedUnitCount) : 0
            i.samples.append((now, done)); i.samples.removeAll { now.timeIntervalSince($0.0) > 6 }
            var speed = 0.0
            if let a = i.samples.first, now.timeIntervalSince(a.0) > 0.5 { speed = max(0, done - a.1) / now.timeIntervalSince(a.0) }
            i.speed = i.speed > 0 ? i.speed * 0.6 + speed * 0.4 : speed; speed = i.speed // steady numbers while several files take turns
            out[path] = Live(fraction: p.isIndeterminate ? -1 : p.fractionCompleted, speed: speed, upload: kind == .uploading, size: size)
        }
        return out
    }
}
