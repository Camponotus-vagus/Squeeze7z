import Foundation

/// What a set of dropped files and folders adds to a queue.
public struct QueueScan: Sendable, Codable {
    public enum Kind: String, Sendable, Codable { case folder, archive }

    public struct Item: Sendable, Codable {
        public var path: String
        public var kind: Kind
        /// Size of all volumes of an archive, or of the files in a folder.
        public var bytes: Int64
    }

    public var items: [Item] = []
    /// Files that are not supported archives, or do not exist.
    public var ignored = 0

    /// A folder is one item, to be compressed. With `archivesInFolders` it is searched for plain archives instead,
    /// leaving out hidden items and the files this program wrote.
    public static func collect(_ urls: [URL], archivesInFolders: Bool) -> QueueScan {
        var scan = QueueScan()
        for url in urls {
            if ArchiveOptimizer.isFolder(url) {
                if archivesInFolders {
                    var found: [URL] = []
                    visit(url, skipHidden: true) { item, _ in
                        if !isOwnOutput(item), ArchiveOptimizer.isPlainArchive(item) { found.append(item) }
                    }
                    found.sort { $0.path.compare($1.path, options: [.caseInsensitive, .numeric]) == .orderedAscending }
                    for item in found { scan.add(item, .archive, ArchiveOptimizer.totalSize(of: item)) }
                } else {
                    var total: Int64 = 0
                    visit(url, skipHidden: false) { _, size in total += size }
                    scan.add(url, .folder, total)
                }
            } else if FileManager.default.fileExists(atPath: url.path), ArchiveOptimizer.isSupportedArchive(url) {
                scan.add(url, .archive, ArchiveOptimizer.totalSize(of: url))
            } else {
                scan.ignored += 1
            }
        }
        return scan
    }

    private mutating func add(_ url: URL, _ kind: Kind, _ bytes: Int64) {
        items.append(Item(path: url.nativePath, kind: kind, bytes: bytes))
    }

    /// `name_optimized.7z`, `name_optimized-2.7z`, …
    static func isOwnOutput(_ url: URL) -> Bool {
        url.lastPathComponent.lowercased().wholeMatch(of: /.*_optimized(-\d+)?\.7z/) != nil
    }

    /// Calls `body` with every regular file below `folder` and its size. Links are not followed, and folders that
    /// cannot be read are passed over.
    private static func visit(_ folder: URL, skipHidden: Bool, _ body: (URL, Int64) -> Void) {
        #if os(Windows)
        for name in (try? WindowsFS.list(folder.path)) ?? [] {
            let item = folder.appendingPathComponent(name)
            guard let status = try? WindowsFS.status(item.path) else { continue }
            if skipHidden, name.hasPrefix(".") || WindowsFS.isHidden(status) { continue }
            switch status.kind {
            case .directory: visit(item, skipHidden: skipHidden, body)
            case .file: body(item, status.size)
            case .link: continue
            }
        }
        #else
        guard let walker = FileManager.default.enumerator(
            at: folder, includingPropertiesForKeys: [.isRegularFileKey, .fileSizeKey],
            options: skipHidden ? [.skipsHiddenFiles, .skipsPackageDescendants] : []) else { return }
        while let item = walker.nextObject() as? URL {
            guard let values = try? item.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey]),
                  values.isRegularFile == true else { continue }
            body(item, Int64(values.fileSize ?? 0))
        }
        #endif
    }
}
