import AppKit
import SyncCore

let args = CommandLine.arguments
func option(_ n: String) -> String? { args.firstIndex(of: n).flatMap { $0 + 1 < args.count ? args[$0 + 1] : nil } }

if let l = option("--locales") { L.folder = URL(fileURLWithPath: l) }
let app = NSApplication.shared
if let out = option("--render") {
    app.setActivationPolicy(.accessory)
    Demo.render(to: out, lang: option("--lang") ?? "en", dark: option("--theme") == "dark")
    exit(0)
}
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.accessory)
app.run()
