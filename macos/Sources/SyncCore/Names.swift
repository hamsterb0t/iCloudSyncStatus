// Joins letters that macOS stores in separate pieces (Hangul jamo, accents), so that Windows shows
// the names correctly. Same rules as windows/src/Names.cs.
import Foundation

public enum Names {
    static func joins(_ c: Unicode.Scalar) -> Bool {
        let v = c.value
        if (0x1160...0x11FF).contains(v) || (0xD7B0...0xD7FB).contains(v) { return true } // vowel / final jamo
        return v >= 0x300 && v <= 0xFFFF && c.properties.generalCategory == .nonspacingMark
    }

    /// Joins split letters only. Full NFC would also replace look-alike characters (such as
    /// compatibility Hanja) with different ones, so each cluster is accepted only if it got shorter.
    public static func compose(_ s: String) -> String {
        let u = Array(s.unicodeScalars)
        guard u.contains(where: joins) else { return s }
        var out = String.UnicodeScalarView()
        var i = 0
        while i < u.count {
            let start = i
            i += 1
            while i < u.count && joins(u[i]) { i += 1 }
            var seg = String.UnicodeScalarView()
            seg.append(contentsOf: u[start..<i])
            let old = String(seg)
            if i - start > 1 {
                let new = old.decomposedStringWithCanonicalMapping.precomposedStringWithCanonicalMapping // in one step, Foundation misses half-joined syllables
                if new.utf16.count < old.utf16.count { out.append(contentsOf: new.unicodeScalars); continue }
            }
            out.append(contentsOf: seg)
        }
        return String(out)
    }

    /// Swift's == treats both spellings as equal. This compares what is really stored.
    public static func identical(_ a: String, _ b: String) -> Bool { a.utf8.elementsEqual(b.utf8) }
    public static func broken(_ name: String) -> Bool { !identical(compose(name), name) }

    static let packages = [".app", ".bundle", ".framework", ".pages", ".numbers", ".key", ".rtfd", ".photoslibrary", ".band", ".logicx",
                           ".fcpbundle", ".imovielibrary", ".xcodeproj", ".xcworkspace", ".playground", ".scriv", ".sparsebundle", ".dtbase2", ".ulysses", ".oo3", ".graffle"]
    public static func isPackage(_ name: String) -> Bool { let n = name.lowercased(); return packages.contains { n.hasSuffix($0) } }

    /// Contents of packages and hidden folders refer to each other by exact name: leave them alone
    public static func protected(_ path: String, root: String) -> Bool {
        let seg = path.dropFirst(root.count).split(separator: "/").map(String.init)
        for (i, s) in seg.enumerated() {
            if s.hasPrefix(".") || s == "node_modules" { return true }
            if i < seg.count - 1 && isPackage(s) { return true }
        }
        return false
    }

    /// For folders outside iCloud Drive (USB sticks, archives before they are sent). Returns (fixed, skipped)
    public static func fixFolder(_ root: String) -> (Int, Int) {
        var found: [(path: String, name: String, dir: Bool)] = [], stack = [root]
        while let d = stack.popLast() {
            for e in FS.list(d) ?? [] {
                let full = d + "/" + e.name
                if protected(full, root: root) { continue }
                if e.isDir && !e.dataless && !isPackage(e.name) { stack.append(full) }
                if broken(e.name) { found.append((d, e.name, e.isDir)) }
            }
        }
        // Files before the folders that contain them
        found.sort { ($0.path.filter { $0 == "/" }.count, $1.dir ? 1 : 0) > ($1.path.filter { $0 == "/" }.count, $0.dir ? 1 : 0) }
        var ok = 0, no = 0
        for f in found { if FS.respell(f.path + "/" + f.name, to: f.path + "/" + compose(f.name)) == 0 { ok += 1 } else { no += 1 } }
        return (ok, no)
    }
}
