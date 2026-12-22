// swift-tools-version:5.7
import PackageDescription

let package = Package(
    name: "iCloudSyncStatus",
    platforms: [.macOS(.v13)],
    targets: [
        .target(name: "SyncCore"),
        .executableTarget(name: "iCloudSyncStatus", dependencies: ["SyncCore"], path: "Sources/App"),
        .testTarget(name: "SyncCoreTests", dependencies: ["SyncCore"]),
    ]
)
