// Texts from locales/*.json, shared with the Windows app. "<key>.mac" replaces "<key>" here.
import Foundation

public enum L {
    public static let codes = ["en", "ko", "ja", "zh-Hans", "zh-Hant", "es", "fr", "de", "pt-BR", "it"]
    public static let names = ["English", "한국어", "日本語", "简体中文", "繁體中文", "Español", "Français", "Deutsch", "Português (Brasil)", "Italiano"]
    public static var folder: URL? = Bundle.main.resourceURL?.appendingPathComponent("locales")
    public private(set) static var code = "en"
    public private(set) static var locale = Locale(identifier: "en")
    static var cur: [String: String] = [:], en: [String: String] = [:]

    public static func load(_ code: String) -> [String: String] {
        guard let u = folder?.appendingPathComponent(code + ".json"), let d = try? Data(contentsOf: u) else { return [:] }
        return (try? JSONDecoder().decode([String: String].self, from: d)) ?? [:]
    }
    public static func fromSystem(_ preferred: [String] = Locale.preferredLanguages) -> String {
        for p in preferred {
            let s = p.split(separator: "-").map(String.init)
            if s[0] == "zh" { return s.contains("Hant") || ["TW", "HK", "MO"].contains(s.last!) ? "zh-Hant" : "zh-Hans" }
            if let c = codes.first(where: { $0.split(separator: "-")[0] == s[0] }) { return c }
        }
        return "en"
    }
    public static func use(_ wanted: String?) {
        code = wanted.flatMap { codes.contains($0) ? $0 : nil } ?? fromSystem()
        if en.isEmpty { en = load("en") }
        cur = code == "en" ? en : load(code)
        // Keep the regional formats of the user when the language matches
        locale = Locale.current.identifier.hasPrefix(code.prefix(2)) ? Locale.current : Locale(identifier: code)
    }
    static func raw(_ k: String) -> String? { cur[k + ".mac"] ?? cur[k] ?? en[k + ".mac"] ?? en[k] }
    static func fill(_ s: String, _ a: [String]) -> String {
        var out = "", rest = Substring(s) // one pass, so a file name that contains {1} is not touched
        while let i = rest.firstIndex(of: "{") {
            out += rest[..<i]
            let t = rest[i...]
            if let n = t.dropFirst().first?.wholeNumberValue, t.dropFirst(2).first == "}", n < a.count { out += a[n]; rest = t.dropFirst(3) } else { out += "{"; rest = t.dropFirst() }
        }
        return out + rest
    }
    public static func t(_ key: String, _ a: String...) -> String { fill(raw(key) ?? key, a) }
    /// Count-dependent text: "<key>.one" is used for 1 when the language has it
    public static func n(_ key: String, _ count: Int, _ more: String...) -> String {
        let one = count == 1 && (cur[key + ".one"] != nil || (cur[key] == nil && en[key + ".one"] != nil))
        return fill(raw(one ? key + ".one" : key) ?? key, [num(count)] + more)
    }
    public static func num(_ n: Int) -> String { let f = NumberFormatter(); f.locale = locale; f.numberStyle = .decimal; return f.string(from: n as NSNumber) ?? "\(n)" }

    public static func size(_ b: Int64) -> String {
        var v = Double(b), i = 0
        let u = ["B", "KB", "MB", "GB", "TB"]
        while v >= 1000 && i < 4 { v /= 1000; i += 1 } // decimal, as the Finder shows it
        return String(format: i < 2 || v >= 100 ? "%.0f" : "%.1f", locale: locale, v) + " " + u[i]
    }
    public static func speed(_ s: Double) -> String { size(Int64(s)) + "/s" }
    public static func eta(_ s: Double) -> String {
        if s < 60 { return t("eta.sec", num(max(1, Int(s)))) }
        if s < 3600 { return t("eta.min", num(Int((s / 60).rounded()))) }
        if s < 86400 { return t("eta.hour", num(Int(s) / 3600), num(Int(s) % 3600 / 60)) }
        return t("eta.day")
    }
    public static func ago(_ d: Date, now: Date = Date()) -> String {
        let s = now.timeIntervalSince(d), c = Calendar.current
        if s < 60 { return t("time.now") }
        if s < 3600 { return t("time.min", num(Int(s / 60))) }
        let f = DateFormatter(); f.locale = locale
        if c.isDate(d, inSameDayAs: now) { return t("time.hour", num(Int(s / 3600))) }
        if let y = c.date(byAdding: .day, value: -1, to: now), c.isDate(d, inSameDayAs: y) { f.timeStyle = .short; return t("time.yesterday", f.string(from: d)) }
        f.setLocalizedDateFormatFromTemplate(c.component(.year, from: d) == c.component(.year, from: now) ? "MMMd" : "yMMMd")
        return f.string(from: d)
    }
    public static func clock(_ d: Date) -> String { let f = DateFormatter(); f.locale = locale; f.timeStyle = .short; return f.string(from: d) }
}
