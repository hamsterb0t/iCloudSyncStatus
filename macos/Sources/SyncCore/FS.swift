// File system calls that keep names byte for byte. Foundation converts file names to the split
// spelling on the way to the system, so it cannot be used to read or repair them.
import Darwin
import Foundation

public struct Entry: Equatable {
    public var name: String
    public var isDir = false, isLink = false, dataless = false, placeholder = false // placeholder: macOS 13, stored as ".name.icloud"
    public var ino: UInt64 = 0, size: Int64 = 0, mtime: Double = 0, ctime: Double = 0
    /// Same content; the change time also moves when iCloud only writes its notes
    public static func == (a: Entry, b: Entry) -> Bool { a.name == b.name && a.isDir == b.isDir && a.dataless == b.dataless && a.ino == b.ino && a.size == b.size && a.mtime == b.mtime }
    public init(name: String, isDir: Bool = false, dataless: Bool = false, ino: UInt64 = 0, size: Int64 = 0, mtime: Double = 0) {
        self.name = name; self.isDir = isDir; self.dataless = dataless; self.ino = ino; self.size = size; self.mtime = mtime
    }
    init(name: String, _ s: stat) {
        self.name = name
        let kind = s.st_mode & S_IFMT
        isDir = kind == S_IFDIR; isLink = kind == S_IFLNK
        dataless = s.st_flags & 0x4000_0000 != 0 // SF_DATALESS: the content is only in the cloud
        ino = UInt64(s.st_ino); size = Int64(s.st_size); mtime = Double(s.st_mtimespec.tv_sec) + Double(s.st_mtimespec.tv_nsec) / 1e9; ctime = Double(s.st_ctimespec.tv_sec)
    }
}

public enum FS {
    /// Looking at a folder must never make iCloud download it
    public static func neverDownload() { _ = setiopolicy_np(3 /* materialize dataless files */, 0 /* process */, 1 /* off */) }

    public static func parent(_ p: String) -> String { guard let i = p.lastIndex(of: "/") else { return "" }; return i == p.startIndex ? "/" : String(p[..<i]) }
    public static func name(_ p: String) -> String { guard let i = p.lastIndex(of: "/") else { return p }; return String(p[p.index(after: i)...]) }
    public static func under(_ p: String, _ dir: String) -> Bool { p == dir || p.hasPrefix(dir + "/") }

    /// nil: the folder cannot be read (see errno)
    public static func list(_ dir: String) -> [Entry]? {
        guard let d = opendir(dir) else { return nil }
        defer { closedir(d) }
        var out: [Entry] = []
        let offset = MemoryLayout<dirent>.offset(of: \dirent.d_name)!
        errno = 0
        while let e = readdir(d) {
            let name = String(cString: UnsafeRawPointer(e).advanced(by: offset).assumingMemoryBound(to: CChar.self))
            if name == "." || name == ".." { continue }
            var s = Darwin.stat()
            if fstatat(dirfd(d), name, &s, AT_SYMLINK_NOFOLLOW) == 0 { out.append(Entry(name: name, s)) }
            errno = 0
        }
        return errno == 0 ? out : nil
    }

    public static func info(_ path: String) -> Entry? {
        var s = Darwin.stat()
        return lstat(path, &s) == 0 ? Entry(name: name(path), s) : nil
    }

    /// The name of an item exactly as the disk has it
    public static func spelling(_ path: String) -> String? { let n = name(path); return list(parent(path))?.first { $0.name == n }?.name }

    /// Gives an item its repaired spelling in one atomic step. Never replaces another item. 0 = done, otherwise errno
    public static func respell(_ from: String, to: String) -> Int32 {
        var a = Darwin.stat(), b = Darwin.stat()
        if lstat(from, &a) != 0 { return errno }
        let r: Int32
        if lstat(to, &b) == 0 {
            // APFS finds the same item under both spellings. Anything else here is a different item.
            if a.st_ino != b.st_ino || a.st_dev != b.st_dev { return EEXIST }
            r = rename(from, to)
        } else {
            r = renamex_np(from, to, UInt32(RENAME_EXCL))
        }
        if r != 0 { return errno }
        guard let now = spelling(to) else { return ENOENT }
        return Names.identical(now, name(to)) ? 0 : ENOTSUP // for example HFS+ always stores the split form
    }

    /// Bytes received and sent on the network cards since the start (32-bit counters of the system, may wrap)
    public static func network() -> [String: (UInt32, UInt32)] {
        var head: UnsafeMutablePointer<ifaddrs>?, out: [String: (UInt32, UInt32)] = [:]
        guard getifaddrs(&head) == 0 else { return out }
        defer { freeifaddrs(head) }
        var p = head
        while let i = p {
            defer { p = i.pointee.ifa_next }
            let n = String(cString: i.pointee.ifa_name)
            guard n.hasPrefix("en"), let a = i.pointee.ifa_addr, a.pointee.sa_family == UInt8(AF_LINK), let d = i.pointee.ifa_data else { continue }
            let x = d.assumingMemoryBound(to: if_data.self).pointee
            out[n] = (x.ifi_ibytes, x.ifi_obytes)
        }
        return out
    }
}
