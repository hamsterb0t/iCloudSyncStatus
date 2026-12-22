// Publishes the progress of an upload the way macOS does it for iCloud files (test helper)
import Foundation
let p = Progress(parent: nil, userInfo: nil)
p.kind = .file; p.fileOperationKind = .uploading; p.fileURL = URL(fileURLWithPath: CommandLine.arguments[1]); p.totalUnitCount = 50_000_000; p.publish()
for _ in 0..<48 { RunLoop.main.run(until: Date().addingTimeInterval(0.25)); p.completedUnitCount += 1_000_000 }
p.unpublish()
