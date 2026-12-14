// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "ZMType",
    platforms: [
        .macOS(.v15)
    ],
    products: [
        .library(
            name: "ZMTypeCore",
            targets: ["ZMTypeCore"]
        ),
        .executable(
            name: "ZMType",
            targets: ["ZMTypeApp"]
        )
    ],
    targets: [
        .target(
            name: "ZMTypeCore",
            path: "Sources/ZMTypeCore"
        ),
        .executableTarget(
            name: "ZMTypeApp",
            dependencies: ["ZMTypeCore"],
            path: "Sources/ZMTypeApp"
        ),
        .testTarget(
            name: "ZMTypeCoreTests",
            dependencies: ["ZMTypeCore"],
            path: "Tests/ZMTypeCoreTests"
        )
    ],
    swiftLanguageModes: [.v5]
)
