#if os(Windows)
import Foundation
import WinSDK

/// An error code of the Windows API, with the system's own text.
struct WindowsError: Error, LocalizedError {
    var code: DWORD
    var path: String

    static let accessDenied: DWORD = 5
    static let sharingViolation: DWORD = 32
    static let lockViolation: DWORD = 33

    var isAccessProblem: Bool {
        code == Self.accessDenied || code == Self.sharingViolation || code == Self.lockViolation
    }

    var message: String {
        var buffer = [WCHAR](repeating: 0, count: 512)
        // FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS
        let length = FormatMessageW(0x1000 | 0x200, nil, code, 0, &buffer, DWORD(buffer.count), nil)
        guard length > 0 else { return "Windows error \(code)" }
        let text = String(decoding: buffer[0..<Int(length)], as: UTF16.self)
        return text.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    var errorDescription: String? { "\(path) (\(message))" }
}

/// The parts of the Windows API the engine needs. Paths may use "/" or "\"; every call goes through the `\\?\`
/// form, so long paths work and names are taken literally.
enum WindowsFS {
    struct Status {
        enum Kind { case directory, file, link }
        var kind: Kind
        var size: Int64
        var attributes: DWORD
        /// Modification time since 1970.
        var seconds: Int
        var nanoseconds: Int

        /// Read-only, hidden and system: the attributes that are carried over to directory entries.
        var keptAttributes: UInt16 { UInt16(attributes & WindowsFS.keptAttributeMask) }
    }

    static let keptAttributeMask: DWORD = 0x7
    private static let readOnly: DWORD = 0x1
    private static let hidden: DWORD = 0x2
    private static let directory: DWORD = 0x10
    private static let normal: DWORD = 0x80
    private static let reparsePoint: DWORD = 0x400
    private static let shareAll: DWORD = 0x7               // read, write, delete
    private static let openExisting: DWORD = 3
    private static let createNew: DWORD = 1
    private static let backupSemantics: DWORD = 0x0200_0000
    private static let openReparsePoint: DWORD = 0x0020_0000
    private static let sequentialScan: DWORD = 0x0800_0000
    private static let deleteOnClose: DWORD = 0x0400_0000
    private static let genericRead: DWORD = 0x8000_0000
    private static let genericWrite: DWORD = 0x4000_0000
    private static let writeAttributes: DWORD = 0x100
    /// 1601 to 1970 in units of 100 ns.
    private static let epochOffset: Int64 = 116_444_736_000_000_000

    // MARK: Paths

    /// Backslashes, and no "/" before a drive letter (some URL forms carry one).
    static func native(_ path: String) -> String {
        let text = path.replacingOccurrences(of: "/", with: "\\")
        let head = Array(text.utf8.prefix(3))
        if head.count == 3, head[0] == 0x5C, head[2] == 0x3A { return String(text.dropFirst()) }
        return text
    }

    /// The `\\?\` form of an absolute path. Relative paths are returned as they are.
    static func extended(_ path: String) -> String {
        let text = native(path)
        if text.hasPrefix("\\\\?\\") || text.hasPrefix("\\\\.\\") { return text }
        let parts = text.split(separator: "\\", omittingEmptySubsequences: true).joined(separator: "\\")
        if text.hasPrefix("\\\\") { return "\\\\?\\UNC\\" + parts }
        let head = Array(text.utf8.prefix(2))
        guard head.count == 2, head[1] == 0x3A else { return text }
        return "\\\\?\\" + (parts.utf8.count == 2 ? parts + "\\" : parts)
    }

    /// Absolute form of a path typed by the user (relative to the current directory, "." and ".." resolved).
    static func absolute(_ path: String) -> String {
        native(path).withCString(encodedAs: UTF16.self) { wide in
            let needed = GetFullPathNameW(wide, 0, nil, nil)
            guard needed > 0 else { return path }
            var buffer = [WCHAR](repeating: 0, count: Int(needed) + 1)
            let length = GetFullPathNameW(wide, DWORD(buffer.count), &buffer, nil)
            guard length > 0, Int(length) < buffer.count else { return path }
            return String(decoding: buffer[0..<Int(length)], as: UTF16.self)
        }
    }

    /// The folder that holds `path`, or nil at the root of a drive or share.
    static func parent(_ path: String) -> String? {
        var text = native(path)
        while text.hasSuffix("\\") { text.removeLast() }
        guard let cut = text.lastIndex(of: "\\") else { return nil }
        let head = String(text[..<cut])
        if head.isEmpty || head == "\\" { return nil }
        return head.hasSuffix(":") ? head + "\\" : head
    }

    /// True for "C:\" and for the root of a share.
    static func isRoot(_ path: String) -> Bool {
        let text = native(path)
        let count = text.split(separator: "\\", omittingEmptySubsequences: true).count
        return text.hasPrefix("\\\\") ? count <= 2 : count <= 1
    }

    private static let reservedNames: Set<String> = {
        var names: Set<String> = ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"]
        for n in 1...9 { names.insert("COM\(n)"); names.insert("LPT\(n)") }
        return names
    }()

    /// Why Windows cannot hold a file with this name as it is, or nil when it can. 7-Zip would change such a name
    /// while extracting.
    static func nameProblem(_ name: String) -> String? {
        if name.unicodeScalars.contains(where: { $0.value < 32 || "<>:\"|?*\\".unicodeScalars.contains($0) }) {
            return "it contains a character that Windows does not allow"
        }
        if name.hasSuffix(" ") || name.hasSuffix(".") { return "it ends with a space or a dot" }
        let stem = name.prefix { $0 != "." }.trimmingCharacters(in: .whitespaces).uppercased()
        if reservedNames.contains(stem) { return "\(stem) is reserved by Windows" }
        return nil
    }

    // MARK: Reading

    private static func find<T>(_ pattern: String, _ body: (HANDLE, inout WIN32_FIND_DATAW) throws -> T) throws -> T {
        var data = WIN32_FIND_DATAW()
        let handle: HANDLE? = pattern.withCString(encodedAs: UTF16.self) {
            FindFirstFileExW($0, FindExInfoBasic, &data, FindExSearchNameMatch, nil, 0)
        }
        guard let handle, handle != INVALID_HANDLE_VALUE else { throw WindowsError(code: GetLastError(), path: pattern) }
        defer { _ = FindClose(handle) }
        return try body(handle, &data)
    }

    private static func name(of data: inout WIN32_FIND_DATAW) -> String {
        withUnsafeBytes(of: &data.cFileName) { raw in
            let units = raw.bindMemory(to: WCHAR.self)
            return String(decoding: units.prefix { $0 != 0 }, as: UTF16.self)
        }
    }

    /// Names in a directory, hidden ones included.
    static func list(_ path: String) throws -> [String] {
        var pattern = extended(path)
        if !pattern.hasSuffix("\\") { pattern += "\\" }
        do {
            return try find(pattern + "*") { handle, data in
                var names: [String] = []
                repeat {
                    let item = name(of: &data)
                    if item != "." && item != ".." { names.append(item) }
                } while FindNextFileW(handle, &data)
                let code = GetLastError()
                guard code == 18 else { throw WindowsError(code: code, path: path) }   // ERROR_NO_MORE_FILES
                return names
            }
        } catch let error as WindowsError {
            if error.code == 2 { return [] }   // the root of an empty volume has no "." entry
            throw WindowsError(code: error.code, path: path)
        }
    }

    /// Kind, size, attributes and time of one item, without following links. Symbolic links and junctions are
    /// links; other reparse points (OneDrive placeholders, deduplicated files) are the files they stand for.
    static func status(_ path: String) throws -> Status {
        let full = extended(path)
        var data = WIN32_FILE_ATTRIBUTE_DATA()
        let found: Bool = full.withCString(encodedAs: UTF16.self) {
            GetFileAttributesExW($0, GetFileExInfoStandard, &data)
        }
        guard found else { throw WindowsError(code: GetLastError(), path: path) }
        let attributes = data.dwFileAttributes
        var kind: Status.Kind = attributes & directory != 0 ? .directory : .file
        if attributes & reparsePoint != 0 {
            let tag = try find(full) { _, found in found.dwReserved0 }
            if tag & 0x2000_0000 != 0 { kind = .link }   // name surrogate
        }
        let ticks = Int64(data.ftLastWriteTime.dwHighDateTime) << 32 | Int64(data.ftLastWriteTime.dwLowDateTime)
        var seconds = (ticks - epochOffset) / 10_000_000
        var rest = (ticks - epochOffset) % 10_000_000
        if rest < 0 { rest += 10_000_000; seconds -= 1 }
        let size = kind == .file ? Int64(data.nFileSizeHigh) << 32 | Int64(data.nFileSizeLow) : 0
        return Status(kind: kind, size: size, attributes: attributes, seconds: Int(seconds), nanoseconds: Int(rest * 100))
    }

    static func isHidden(_ status: Status) -> Bool { status.attributes & hidden != 0 }

    /// Feeds the content of a file to `body`, 1 MiB at a time.
    static func read(_ path: String, _ body: (UnsafeRawBufferPointer) throws -> Void) throws {
        let handle = try open(path, access: genericRead, disposition: openExisting, flags: sequentialScan)
        defer { _ = CloseHandle(handle) }
        let chunk = 1 << 20
        let buffer = UnsafeMutableRawBufferPointer.allocate(byteCount: chunk, alignment: 16)
        defer { buffer.deallocate() }
        while true {
            var count: DWORD = 0
            guard ReadFile(handle, buffer.baseAddress, DWORD(chunk), &count, nil) else {
                throw WindowsError(code: GetLastError(), path: path)
            }
            if count == 0 { return }
            try body(UnsafeRawBufferPointer(rebasing: buffer[0..<Int(count)]))
        }
    }

    private static func open(_ path: String, access: DWORD, disposition: DWORD, flags: DWORD) throws -> HANDLE {
        let handle: HANDLE? = extended(path).withCString(encodedAs: UTF16.self) {
            CreateFileW($0, access, shareAll, nil, disposition, flags, nil)
        }
        guard let handle, handle != INVALID_HANDLE_VALUE else { throw WindowsError(code: GetLastError(), path: path) }
        return handle
    }

    struct Identity: Equatable {
        var volume: DWORD
        var high: DWORD
        var low: DWORD
    }

    /// Identity of a file or folder on its volume, following links. Nil when it does not exist or cannot be opened.
    static func identity(_ path: String) -> Identity? {
        guard let handle = try? open(path, access: 0, disposition: openExisting, flags: backupSemantics) else { return nil }
        defer { _ = CloseHandle(handle) }
        var info = BY_HANDLE_FILE_INFORMATION()
        guard GetFileInformationByHandle(handle, &info) else { return nil }
        return Identity(volume: info.dwVolumeSerialNumber, high: info.nFileIndexHigh, low: info.nFileIndexLow)
    }

    /// True when a file can be created in the folder (tried with one that deletes itself).
    static func canWrite(in folder: String) -> Bool {
        let probe = native(folder) + "\\." + UUID().uuidString + ".squeeze7z-probe"
        guard let handle = try? open(probe, access: genericWrite, disposition: createNew, flags: deleteOnClose) else { return false }
        _ = CloseHandle(handle)
        return true
    }

    /// Bytes the user can still write on the volume of `path`.
    static func freeSpace(_ path: String) -> Int64? {
        var available = ULARGE_INTEGER()
        let ok: Bool = (native(path) + "\\").withCString(encodedAs: UTF16.self) {
            GetDiskFreeSpaceExW($0, &available, nil, nil)
        }
        return ok ? Int64(clamping: available.QuadPart) : nil
    }

    // MARK: Writing

    static func makeDirectory(_ path: String) throws {
        let ok: Bool = extended(path).withCString(encodedAs: UTF16.self) { CreateDirectoryW($0, nil) }
        guard ok else { throw WindowsError(code: GetLastError(), path: path) }
    }

    /// Copies a file with its attributes and modification time; fails when `destination` exists.
    static func copyFile(from source: String, to destination: String) throws {
        let ok: Bool = extended(source).withCString(encodedAs: UTF16.self) { from in
            extended(destination).withCString(encodedAs: UTF16.self) { to in CopyFileW(from, to, true) }
        }
        guard ok else { throw WindowsError(code: GetLastError(), path: source) }
    }

    /// Renames a file, copying it when the destination is on another volume. Never replaces an existing file.
    static func move(from source: String, to destination: String) throws {
        for attempt in 1... {
            // MOVEFILE_COPY_ALLOWED | MOVEFILE_WRITE_THROUGH
            let ok: Bool = extended(source).withCString(encodedAs: UTF16.self) { from in
                extended(destination).withCString(encodedAs: UTF16.self) { to in MoveFileExW(from, to, 0x2 | 0x8) }
            }
            if ok { return }
            // A new file is often held for a moment by an antivirus.
            let error = WindowsError(code: GetLastError(), path: destination)
            guard error.isAccessProblem, attempt < 10 else { throw error }
            Sleep(200)
        }
    }

    static func setModificationTime(_ path: String, seconds: Int, nanoseconds: Int) throws {
        let handle = try open(path, access: writeAttributes, disposition: openExisting, flags: backupSemantics | openReparsePoint)
        defer { _ = CloseHandle(handle) }
        let ticks = Int64(seconds) * 10_000_000 + Int64(nanoseconds / 100) + epochOffset
        var time = FILETIME()
        time.dwLowDateTime = DWORD(truncatingIfNeeded: ticks)
        time.dwHighDateTime = DWORD(truncatingIfNeeded: ticks >> 32)
        guard SetFileTime(handle, nil, nil, &time) else { throw WindowsError(code: GetLastError(), path: path) }
    }

    /// Sets the read-only, hidden and system attributes (and no other).
    static func setAttributes(_ path: String, _ attributes: UInt16) throws {
        let wanted = DWORD(attributes) & keptAttributeMask
        let ok: Bool = extended(path).withCString(encodedAs: UTF16.self) {
            SetFileAttributesW($0, wanted == 0 ? normal : wanted)
        }
        guard ok else { throw WindowsError(code: GetLastError(), path: path) }
    }

    /// Deletes a file or a whole tree, read-only items included. Links are deleted, not followed. A file that is
    /// still held for a moment (by a 7-Zip that was just stopped, or an antivirus) is tried again.
    static func remove(_ path: String) {
        for attempt in 0..<10 {
            if attempt > 0 { Sleep(100) }
            if removeOnce(path) { return }
        }
    }

    private static func removeOnce(_ path: String) -> Bool {
        let item: Status
        do { item = try status(path) } catch {
            let code = (error as? WindowsError)?.code
            return code == 2 || code == 3   // not there
        }
        if item.kind == .directory {
            for name in (try? list(path)) ?? [] { _ = removeOnce(path + "\\" + name) }
        }
        if item.attributes & readOnly != 0 { try? setAttributes(path, 0) }
        return extended(path).withCString(encodedAs: UTF16.self) { wide -> Bool in
            item.attributes & directory != 0 ? RemoveDirectoryW(wide) : DeleteFileW(wide)
        }
    }

    // MARK: Recycle Bin

    /// Whether Windows would keep these files in the Recycle Bin. It deletes for good what is on a network or
    /// removable drive, what does not fit in the bin of the drive, and everything when the bin is turned off.
    static func canRecycle(_ paths: [String]) -> Bool {
        var bytes: [String: Int64] = [:]
        for path in paths {
            let text = native(path)
            guard text.utf16.count < 259, let root = volumeRoot(text), let item = try? status(text) else { return false }
            bytes[root, default: 0] += item.size
        }
        return bytes.allSatisfy { root, size in
            root.withCString(encodedAs: UTF16.self) { GetDriveTypeW($0) } == 3   // DRIVE_FIXED
                && fitsRecycleBin(bytes: size, settings: recycleBinSettings(root))
        }
    }

    struct RecycleBinSettings {
        /// "Don't move files to the Recycle Bin", for the drive or as a policy.
        var isOff: Bool
        /// Nil until Windows has written one for the drive.
        var maxMegabytes: Int64?
        var diskBytes: Int64
    }

    /// Without a stored limit Windows uses at least 5% of the drive.
    static func fitsRecycleBin(bytes: Int64, settings: RecycleBinSettings?) -> Bool {
        guard let settings, !settings.isOff else { return false }
        return bytes < (settings.maxMegabytes.map { $0 << 20 } ?? settings.diskBytes / 20)
    }

    /// "C:\" or the folder another volume is mounted on.
    private static func volumeRoot(_ path: String) -> String? {
        var buffer = [WCHAR](repeating: 0, count: 300)
        let ok: Bool = path.withCString(encodedAs: UTF16.self) { GetVolumePathNameW($0, &buffer, DWORD(300)) }
        return ok ? String(decoding: buffer.prefix { $0 != 0 }, as: UTF16.self) : nil
    }

    private static func recycleBinSettings(_ root: String) -> RecycleBinSettings? {
        var buffer = [WCHAR](repeating: 0, count: 100)
        let named: Bool = root.withCString(encodedAs: UTF16.self) { GetVolumeNameForVolumeMountPointW($0, &buffer, DWORD(100)) }
        // \\?\Volume{GUID}\
        let volume = String(decoding: buffer.prefix { $0 != 0 }, as: UTF16.self)
        var total = ULARGE_INTEGER()
        let sized: Bool = root.withCString(encodedAs: UTF16.self) { GetDiskFreeSpaceExW($0, nil, &total, nil) }
        guard named, sized, let open = volume.firstIndex(of: "{"), let close = volume.firstIndex(of: "}") else { return nil }
        let explorer = "Software\\Microsoft\\Windows\\CurrentVersion\\"
        let drive = explorer + "Explorer\\BitBucket\\Volume\\" + volume[open...close]
        let policy = explorer + "Policies\\Explorer"
        let off = registryNumber(currentUser, drive, "NukeOnDelete") ?? 0 != 0
            || registryNumber(currentUser, policy, "NoRecycleFiles") ?? 0 != 0
            || registryNumber(localMachine, policy, "NoRecycleFiles") ?? 0 != 0
        return RecycleBinSettings(isOff: off, maxMegabytes: registryNumber(currentUser, drive, "MaxCapacity").map(Int64.init),
                                  diskBytes: Int64(clamping: total.QuadPart))
    }

    // HKEY_CURRENT_USER and HKEY_LOCAL_MACHINE
    private static let currentUser = Int(Int32(bitPattern: 0x8000_0001))
    private static let localMachine = Int(Int32(bitPattern: 0x8000_0002))

    private static func registryNumber(_ root: Int, _ key: String, _ name: String) -> DWORD? {
        var value: DWORD = 0
        var size = DWORD(MemoryLayout<DWORD>.size)
        let result = key.withCString(encodedAs: UTF16.self) { wideKey in
            name.withCString(encodedAs: UTF16.self) { wideName in
                // RRF_RT_REG_DWORD
                RegGetValueW(HKEY(bitPattern: root), wideKey, wideName, 0x10, nil, &value, &size)
            }
        }
        return result == 0 ? value : nil
    }

    static func moveToRecycleBin(_ path: String) throws {
        let text = native(path)
        guard canRecycle([text]) else {
            throw OptimizerError.folderProblem("\(text) cannot be moved to the Recycle Bin.")
        }
        // The list of paths ends with a second NUL.
        let list = Array(text.utf16) + [0, 0]
        var aborted = false
        let code: Int32 = list.withUnsafeBufferPointer { names in
            var operation = SHFILEOPSTRUCTW()
            operation.wFunc = 3   // FO_DELETE
            operation.pFrom = names.baseAddress
            // FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI | FOF_WANTNUKEWARNING: Windows asks
            // before deleting a file that does not fit in the Recycle Bin.
            operation.fFlags = 0x0004 | 0x0010 | 0x0040 | 0x0400 | 0x4000
            let result = SHFileOperationW(&operation)
            aborted = operation.fAnyOperationsAborted.boolValue
            return Int32(result)
        }
        guard code == 0, !aborted, (try? status(text)) == nil else {
            throw OptimizerError.folderProblem("\(text) could not be moved to the Recycle Bin (code \(code)).")
        }
    }

    // MARK: Processes

    static func isProcessAlive(_ pid: Int32) -> Bool {
        // SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION
        guard let handle = OpenProcess(0x0010_0000 | 0x1000, false, DWORD(bitPattern: pid)) else {
            return GetLastError() == WindowsError.accessDenied
        }
        defer { _ = CloseHandle(handle) }
        return WaitForSingleObject(handle, 0) == 258   // WAIT_TIMEOUT
    }

    static func terminate(_ pid: Int32) {
        guard let handle = OpenProcess(0x0001, false, DWORD(bitPattern: pid)) else { return }   // PROCESS_TERMINATE
        _ = TerminateProcess(handle, 1)
        _ = CloseHandle(handle)
    }
}
#endif
