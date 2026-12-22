// Live progress of single files. macOS publishes it for the Finder; any app may listen.
import Foundation

public final class Transfers { // main thread only
    public struct Live: Equatable { public var fraction: Double, speed: Double, upload: Bool, size: Int64 }
    final class Item { let progress: Progress, upload: Bool; var samples: [(Date, Double)] = []; init(_ p: Progress, _ u: Bool) { progress = p; upload = u } }
    var subs: [String: Any] = [:], items: [String: Item] = [:]
    public init() {}

    /// Listen for everything directly inside these folders
    public func watch(_ folders: Set<String>) {
        for (f, s) in subs where !folders.contains(f) { Progress.removeSubscriber(s); subs[f] = nil }
        for f in folders where subs[f] == nil {
            subs[f] = Progress.addSubscriber(forFileURL: Cloud.url(f)) { [weak self] p in
                guard let path = p.fileURL?.path ?? (p.userInfo[.fileURLKey] as? URL)?.path, let kind = p.fileOperationKind, kind == .uploading || kind == .downloading else { return nil }
                let i = Item(p, kind == .uploading)
                self?.items[path] = i
                return { [weak self] in if self?.items[path] === i { self?.items[path] = nil } }
            }
        }
    }

    public func read(_ now: Date = Date()) -> [String: Live] {
        var out: [String: Live] = [:]
        for (path, i) in items {
            let p = i.progress
            if p.isFinished || p.isCancelled { continue }
            let bytes = p.kind == .file && p.totalUnitCount > 0
            let size = bytes ? p.totalUnitCount : 0, done = bytes ? Double(p.completedUnitCount) : 0
            i.samples.append((now, done)); i.samples.removeAll { now.timeIntervalSince($0.0) > 6 }
            var speed = 0.0
            if let a = i.samples.first, now.timeIntervalSince(a.0) > 0.5 { speed = max(0, done - a.1) / now.timeIntervalSince(a.0) }
            out[path] = Live(fraction: p.isIndeterminate ? -1 : p.fractionCompleted, speed: speed, upload: i.upload, size: size)
        }
        return out
    }
}
