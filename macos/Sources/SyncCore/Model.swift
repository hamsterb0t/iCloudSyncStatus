import Foundation

public enum Kind: String { // stored in activity.tsv
    case downloaded, addedCloud, addedLocal, modified, deleted, renamed, freedUp, synced, uploaded, nameFixed
    public var label: String { L.t("kind." + rawValue) }
}

public struct Activity: Equatable {
    public var time: Date, kind: Kind, path: String, detail: String?
    public init(time: Date, kind: Kind, path: String, detail: String? = nil) { self.time = time; self.kind = kind; self.path = path; self.detail = detail }
}

public struct Problem: Equatable {
    public var path: String, reason: String, why: String // why: key of the explanation. reason: text from macOS, or a key for name problems
    public var text: String { why == "why.name" ? L.t(reason) : reason }
    public init(path: String, reason: String, why: String) { self.path = path; self.reason = reason; self.why = why }
    public var key: String { path + "|" + reason }
}

public struct Pending: Equatable {
    public var path: String, size: Int64, upload: Bool, since: Date
    public var fraction = -1.0, speed = 0.0, active = false // fraction < 0: unknown
    public var alive = Date.distantPast // last time any upload moved on
    public init(path: String, size: Int64, upload: Bool, since: Date, fraction: Double = -1, speed: Double = 0, active: Bool = false) {
        self.path = path; self.size = size; self.upload = upload; self.since = since; self.fraction = fraction; self.speed = speed; self.active = active
    }
    public var remaining: Int64 { fraction < 0 ? size : Int64(Double(size) * (1 - min(1, fraction))) }
    /// Waiting for too long: half an hour, plus the time that a file of this size needs on a slow line (0.5 MB/s)
    public func stale(_ now: Date) -> Bool { upload && !active && now.timeIntervalSince(max(since, alive)) > 1800 + Double(size) / 500_000 }
}

public struct Transfer: Equatable {
    public var count = 0, stale = 0, remaining: Int64 = 0, speed = 0.0
    public init() {}
    public var eta: Double { speed > 1 ? Double(remaining) / speed : -1 }
}

public enum SyncState { case ok, syncing, error, noFolder, noAccess, stale, hidden, checking }

public struct Snapshot {
    public var root = ""
    public var activities: [Activity] = [], problems: [Problem] = [], pending: [Pending] = [], nameIssues: [String] = []
    public var rootExists = true, access = true, scanned = false, scanning = false, autoFix = false, namesBusy = false
    public var problemsHidden = false, staleHidden = false
    public var localCount = 0, cloudOnly = 0, localBytes: Int64 = 0, ignored = 0, undoable = 0
    public var netDown = 0.0, netUp = 0.0
    public var lastScan: Date?
    public init() {}

    public func transfer(upload: Bool, now: Date = Date()) -> Transfer {
        var t = Transfer()
        for p in pending where p.upload == upload { t.count += 1; t.remaining += p.remaining; t.speed += p.speed; if p.stale(now) { t.stale += 1 } }
        return t
    }
    public var state: SyncState {
        if !rootExists { return .noFolder }
        if !access { return .noAccess }
        if !scanned { return .checking }
        if !problems.isEmpty && !problemsHidden { return .error }
        let d = transfer(upload: false), u = transfer(upload: true)
        if d.count > 0 || u.count > u.stale { return .syncing }
        if u.stale > 0 && !staleHidden { return .stale }
        return problems.isEmpty && u.stale == 0 ? .ok : .hidden
    }
    public var title: String {
        switch state {
        case .noFolder: return L.t("st.noFolder")
        case .noAccess: return L.t("st.noAccess")
        case .checking: return L.t("st.checking")
        case .error: return L.n("st.errors", problems.count)
        case .stale: return L.n("st.stale", transfer(upload: true).stale)
        case .hidden: return L.t("st.hidden")
        case .ok: return L.t("st.ok")
        case .syncing:
            let d = transfer(upload: false), u = transfer(upload: true), up = u.count - u.stale
            if d.count > 0 && up > 0 { return L.t("st.both", L.num(d.count), L.num(up)) }
            return d.count > 0 ? L.n("st.down", d.count) : L.n("st.up", up)
        }
    }
    public var subtitle: String {
        let d = transfer(upload: false), u = transfer(upload: true)
        switch state {
        case .noFolder: return L.t("st.noFolder.sub")
        case .noAccess: return L.t("st.noAccess.sub")
        case .checking: return L.t("wait")
        case .error: return d.count + u.count > 0 ? transferLine : L.t("st.errors.sub")
        case .stale: return L.t("st.stale.sub")
        case .hidden: return L.t("st.hidden.sub")
        case .ok: return L.t("st.ok.sub", lastScan.map { L.clock($0) } ?? "–")
        case .syncing:
            var s = [L.t("left.size", L.size(d.remaining + u.remaining))]
            if d.speed == 0 || u.speed == 0, d.speed + u.speed > 0 { s.append(L.speed(d.speed + u.speed)) } // both: see the line above the list
            if d.speed + u.speed > 1 { s.append(L.t("left.time", L.eta(max(d.eta, u.eta)))) }
            return s.joined(separator: " · ")
        }
    }
    public var transferLine: String {
        func part(_ t: Transfer, _ arrow: String) -> String? {
            if t.count == 0 { return nil }
            var s = arrow + " " + L.num(t.count) + " · " + L.size(t.remaining)
            if t.stale > 0 { s += " (" + L.n("stalled", t.stale) + ")" }
            if t.speed > 0 { s += " · " + L.speed(t.speed) }
            return s
        }
        return [part(transfer(upload: false), "↓"), part(transfer(upload: true), "↑")].compactMap { $0 }.joined(separator: "   ")
    }
}

/// What iCloud says about one item
public struct ItemStatus: Equatable {
    public var inCloudOnly = false, uploaded = true, uploading = false, downloading = false, ignored = false
    public var unsure = false // iCloud gave no answer: ask again, and never take it for "done"
    public var error: String?
    public init(inCloudOnly: Bool = false, uploaded: Bool = true, uploading: Bool = false, downloading: Bool = false, ignored: Bool = false, unsure: Bool = false, error: String? = nil) {
        self.inCloudOnly = inCloudOnly; self.uploaded = uploaded; self.uploading = uploading; self.downloading = downloading; self.ignored = ignored; self.unsure = unsure; self.error = error
    }
    public var settled: Bool { uploaded && !uploading && !downloading && !unsure && error == nil }
}

public enum Cloud {
    static let keys: Set<URLResourceKey> = [.ubiquitousItemDownloadingStatusKey, .ubiquitousItemIsDownloadingKey, .ubiquitousItemIsUploadedKey, .ubiquitousItemIsUploadingKey,
                                           .ubiquitousItemUploadingErrorKey, .ubiquitousItemDownloadingErrorKey, .ubiquitousItemIsExcludedFromSyncKey]
    public static func url(_ path: String) -> URL { path.withCString { URL(fileURLWithFileSystemRepresentation: $0, isDirectory: false, relativeTo: nil) } }

    public static func status(_ path: String, _ e: Entry) -> ItemStatus {
        guard let v = try? url(path).resourceValues(forKeys: keys) else { return ItemStatus(inCloudOnly: e.dataless, unsure: true) }
        var s = ItemStatus()
        s.inCloudOnly = e.dataless || v.ubiquitousItemDownloadingStatus == .notDownloaded
        s.uploaded = v.ubiquitousItemIsUploaded ?? true
        s.unsure = v.ubiquitousItemIsUploaded == nil && !e.isDir && !s.inCloudOnly
        s.uploading = v.ubiquitousItemIsUploading ?? false
        s.downloading = v.ubiquitousItemIsDownloading ?? false
        s.ignored = v.ubiquitousItemIsExcludedFromSync ?? false
        // "Server not available" only means offline; iCloud retries by itself
        if let x = v.ubiquitousItemUploadingError ?? v.ubiquitousItemDownloadingError, x.code != NSUbiquitousFileUbiquityServerNotAvailable { s.error = x.localizedDescription }
        return s
    }
}
