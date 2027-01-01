import Foundation
import Testing
@testable import Squeeze7zCore

@Suite struct QueueScanTests {
    @Test func foldersAreItemsOrAreSearched() throws {
        let dir = try TestSupport.makeTempDir("scan")
        defer { try? FileManager.default.removeItem(at: dir) }
        let inner = dir.appendingPathComponent("In/Deep", isDirectory: true)
        try FileManager.default.createDirectory(at: inner, withIntermediateDirectories: true)
        for name in ["a10.zip", "a2.zip", "app.jar", "a2_optimized.7z", "b_optimized-3.7z", ".hidden.zip", "note.txt"] {
            try Data(count: 10).write(to: inner.appendingPathComponent(name))
        }
        let folder = dir.appendingPathComponent("In", isDirectory: true)
        let text = inner.appendingPathComponent("note.txt")
        let missing = dir.appendingPathComponent("missing.zip")

        let whole = QueueScan.collect([folder, text, missing], archivesInFolders: false)
        #expect(whole.items.map(\.kind) == [.folder])
        #expect(whole.items.first?.path == folder.nativePath)
        #expect(whole.items.first?.bytes == 70)
        #expect(whole.ignored == 2)

        let searched = QueueScan.collect([folder, inner.appendingPathComponent("app.jar")], archivesInFolders: true)
        #expect(searched.items.map { PathText.lastComponent($0.path) } == ["a2.zip", "a10.zip", "app.jar"])
        #expect(searched.items.allSatisfy { $0.kind == .archive && $0.bytes == 10 })
        #expect(searched.ignored == 0)
    }
}
