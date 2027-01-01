#if os(Windows)
import Foundation
import Testing
import WinSDK
@testable import Squeeze7zCore

@Suite struct WindowsPathTests {
    @Test func pathForms() {
        #expect(WindowsFS.native("C:/a/b c") == "C:\\a\\b c")
        #expect(WindowsFS.native("/C:/a") == "C:\\a")
        #expect(WindowsFS.extended("C:/a//b/") == "\\\\?\\C:\\a\\b")
        #expect(WindowsFS.extended("C:/") == "\\\\?\\C:\\")
        #expect(WindowsFS.extended("//srv/share/x") == "\\\\?\\UNC\\srv\\share\\x")
        #expect(WindowsFS.parent("C:/a/b") == "C:\\a")
        #expect(WindowsFS.parent("C:/a") == "C:\\")
        #expect(WindowsFS.parent("C:/") == nil)
        #expect(WindowsFS.isRoot("C:/") && !WindowsFS.isRoot("C:/a"))
        #expect(HostProcess.url(forArgument: "C:\\a\\..\\b").nativePath == "C:\\b")
    }

    @Test func namesWindowsCannotHold() {
        for name in ["a:b", "what?", "con", "NUL.txt", "end.", "end ", "a|b"] {
            #expect(WindowsFS.nameProblem(name) != nil, "\(name)")
        }
        for name in ["a.b", ".hidden", "console", "com10", "è una prova.txt", "a [1]"] {
            #expect(WindowsFS.nameProblem(name) == nil, "\(name)")
        }
    }

    @Test func windowsOutputIsParsed() throws {
        let listing = ["", "--", "Path = C:\\x.7z", "Type = 7z", "Physical Size = 20", "", "----------",
                       "Path = sub\\a.txt", "Size = 3", "Attributes = A", "CRC = ED6F7A7A", "", "Path = sub", "Attributes = D", "", ""]
            .joined(separator: "\r\n")
        let output = ProcessOutput(exitCode: 0, standardOutput: Data(listing.utf8), standardError: Data())
        let parsed = try ListingParser.parse(output.outputText, archivePath: "C:/x.7z", fallbackPhysicalSize: 0)
        #expect(parsed.entries.map(\.path) == ["sub/a.txt", "sub"])
        #expect(parsed.entries.map(\.isDirectory) == [false, true])
        let progress = SevenZipTool.parseProgress(Data(" 10% 1 + a\\b.txt\r\n 42% 12 + a\\c.txt\r\n".utf8))
        #expect(progress == ToolProgress(percent: 42, files: 12, currentFile: "a/c.txt"))
    }
}

@Suite struct WindowsRoundTripTests {
    private func settings(_ mode: OptimizationMode, out: URL) -> OptimizerSettings {
        var s = OptimizerSettings()
        s.mode = mode
        s.outputDirectory = out
        return s
    }

    @Test(arguments: [OptimizationMode.fast, .smart, .normal])
    func folderRoundTrips(mode: OptimizationMode) async throws {
        let dir = try TestSupport.makeTempDir("win-folder")
        defer { FileTree.forceRemove(dir) }
        let folder = dir.appendingPathComponent("Mia cartella è [1]", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try TestSupport.makeMixedTree(at: folder)
        // A read-only file, a hidden one, and a path longer than 260 characters.
        try WindowsFS.setAttributes(folder.appendingPathComponent("docs/note1.txt").path, 0x1)
        try WindowsFS.setAttributes(folder.appendingPathComponent("docs/note2.txt").path, 0x2)
        try WindowsFS.setAttributes(folder.appendingPathComponent("empty").path, 0x2)
        var deep = folder.path
        for i in 0..<6 {
            deep += "/" + String(repeating: "d\(i)", count: 25)
            try WindowsFS.makeDirectory(deep)
        }
        try WindowsFS.copyFile(from: folder.path + "/src/main.py", to: deep + "/main.py")
        let expected = try TestSupport.fingerprint(folder)
        let folders = try TestSupport.directoryMetadata(folder)

        let temp = dir.appendingPathComponent("temp", isDirectory: true)
        let out = dir.appendingPathComponent("out", isDirectory: true)
        let log = TestSupport.EventLog()
        let result = try await ArchiveOptimizer(tool: try TestSupport.tool(), settings: settings(mode, out: out),
                                                temporaryDirectory: temp).optimize(folder, progress: log.add)
        #expect(result.outcome == .optimized)
        let output = try #require(result.outputURL)
        #expect(output.lastPathComponent == "Mia cartella è [1].7z")
        #expect(TestSupport.size(output) == result.optimizedBytes)
        let extracted = dir.appendingPathComponent("x", isDirectory: true)
        try TestSupport.extract(output, into: extracted)
        let copy = extracted.appendingPathComponent(folder.lastPathComponent)
        #expect(try TestSupport.fingerprint(copy) == expected)
        #expect(try TestSupport.directoryMetadata(copy) == folders)
        #expect(try TestSupport.fingerprint(folder) == expected)
        #expect(TestSupport.entries(in: temp).isEmpty)
    }

    @Test(arguments: ["zip", "tar", "7z"])
    func archiveRoundTrips(type: String) async throws {
        let dir = try TestSupport.makeTempDir("win-archive")
        defer { FileTree.forceRemove(dir) }
        let tree = dir.appendingPathComponent("tree", isDirectory: true)
        try FileManager.default.createDirectory(at: tree, withIntermediateDirectories: true)
        try TestSupport.makeMixedTree(at: tree)
        let archive = dir.appendingPathComponent("vecchio è.\(type)")
        try TestSupport.makeArchive(from: tree, at: archive, type: type, extra: type == "tar" ? [] : ["-mx=1"])
        let result = try await ArchiveOptimizer(tool: try TestSupport.tool(), settings: OptimizerSettings(),
                                                temporaryDirectory: dir.appendingPathComponent("temp"))
            .optimize(archive) { _ in }
        #expect(result.outcome == .optimized)
        let output = try #require(result.outputURL)
        #expect(output.lastPathComponent == "vecchio è_optimized.7z")
        let before = try WindowsFS.status(archive.path), after = try WindowsFS.status(output.path)
        #expect(before.seconds == after.seconds)
        let extracted = dir.appendingPathComponent("x", isDirectory: true)
        try TestSupport.extract(output, into: extracted)
        #expect(try TestSupport.fingerprint(extracted) == TestSupport.fingerprint(tree))
    }

    @Test func replacedArchiveGoesToTheRecycleBin() async throws {
        let dir = try TestSupport.makeTempDir("win-replace")
        defer { FileTree.forceRemove(dir) }
        let tree = dir.appendingPathComponent("tree", isDirectory: true)
        try FileManager.default.createDirectory(at: tree, withIntermediateDirectories: true)
        try TestSupport.textBytes(60_000).write(to: tree.appendingPathComponent("a.txt"))
        let archive = dir.appendingPathComponent("old.zip")
        try TestSupport.makeArchive(from: tree, at: archive, type: "zip", extra: ["-mx=1"])
        guard WindowsFS.canRecycle(archive.path) else { return }
        var s = OptimizerSettings()
        s.outputMode = .replaceOriginal
        let result = try await ArchiveOptimizer(tool: try TestSupport.tool(), settings: s,
                                                temporaryDirectory: dir.appendingPathComponent("temp"))
            .optimize(archive) { _ in }
        #expect(result.outputURL?.lastPathComponent == "old.7z")
        #expect((try? WindowsFS.status(archive.path)) == nil)
    }

    @Test func networkPathsAreNeverRecycled() {
        #expect(!WindowsFS.canRecycle("\\\\server\\share\\a.zip"))
        #expect(!WindowsFS.canRecycle("C:/" + String(repeating: "a", count: 300)))
    }

    @Test func outputInsideTheFolderIsRefused() async throws {
        let dir = try TestSupport.makeTempDir("win-inside")
        defer { FileTree.forceRemove(dir) }
        try Data("x".utf8).write(to: dir.appendingPathComponent("a.txt"))
        let optimizer = ArchiveOptimizer(tool: try TestSupport.tool(),
                                         settings: settings(.smart, out: dir.appendingPathComponent("new/sub")))
        await #expect(throws: OptimizerError.self) { try await optimizer.optimize(dir) { _ in } }
        #expect(TestSupport.entries(in: dir) == ["a.txt"])
    }

    @Test func junctionsAreRefusedAndNotFollowed() async throws {
        let dir = try TestSupport.makeTempDir("win-junction")
        defer { FileTree.forceRemove(dir) }
        let target = dir.appendingPathComponent("target", isDirectory: true)
        let folder = dir.appendingPathComponent("folder", isDirectory: true)
        for url in [target, folder] { try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true) }
        try Data("keep".utf8).write(to: target.appendingPathComponent("keep.txt"))
        let link = folder.appendingPathComponent("link")
        let cmd = "C:\\Windows\\System32\\cmd.exe"
        #expect(try TestSupport.runSystem(cmd, ["/c", "mklink", "/J", link.nativePath, target.nativePath]) == 0)
        #expect(try WindowsFS.status(link.path).kind == .link)
        let optimizer = ArchiveOptimizer(tool: try TestSupport.tool(), settings: OptimizerSettings())
        await #expect(throws: OptimizerError.self) { try await optimizer.optimize(folder) { _ in } }
        FileTree.forceRemove(folder)
        #expect(!FileManager.default.fileExists(atPath: folder.path))
        #expect(FileManager.default.fileExists(atPath: target.appendingPathComponent("keep.txt").path))
    }

    @Test func aFileInUseIsReportedAsUnreadable() async throws {
        let dir = try TestSupport.makeTempDir("win-locked")
        defer { FileTree.forceRemove(dir) }
        let folder = dir.appendingPathComponent("folder", isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let file = folder.appendingPathComponent("open.txt")
        try Data("x".utf8).write(to: file)
        // Opened without sharing, as an editor may do.
        let handle: HANDLE? = file.nativePath.withCString(encodedAs: UTF16.self) {
            CreateFileW($0, 0x8000_0000, 0, nil, 3, 0x80, nil)
        }
        let held = try #require(handle)
        defer { _ = CloseHandle(held) }
        let optimizer = ArchiveOptimizer(tool: try TestSupport.tool(), settings: OptimizerSettings())
        do {
            _ = try await optimizer.optimize(folder) { _ in }
            Issue.record("the locked file was accepted")
        } catch {
            guard case OptimizerError.unreadable(let text) = error else { Issue.record("\(error)"); return }
            #expect(text.contains("open.txt"))
        }
    }

    @Test func processesAreTracked() {
        #expect(WindowsFS.isProcessAlive(ProcessInfo.processInfo.processIdentifier))
        #expect(!WindowsFS.isProcessAlive(0x7FFF_FFF0))
    }
}
#endif
