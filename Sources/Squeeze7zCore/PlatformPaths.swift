import Foundation

extension URL {
    /// The path in the form the operating system and 7-Zip expect: backslashes on Windows, `path` elsewhere.
    var nativePath: String {
        #if os(Windows)
        return WindowsFS.native(path)
        #else
        return path
        #endif
    }
}

enum PathText {
    /// Last component of a path given as text.
    static func lastComponent(_ path: String) -> String {
        #if os(Windows)
        return path.split(whereSeparator: { $0 == "/" || $0 == "\\" }).last.map(String.init) ?? path
        #else
        return (path as NSString).lastPathComponent
        #endif
    }

    /// Output of 7-Zip as text. On Windows lines end in CR LF, which Swift reads as one character that is not "\n".
    static func decode(_ data: Data) -> String {
        #if os(Windows)
        var bytes: [UInt8] = []
        bytes.reserveCapacity(data.count)
        for byte in data {
            if byte == 0x0A, bytes.last == 0x0D { bytes.removeLast() }
            bytes.append(byte)
        }
        return String(decoding: bytes, as: UTF8.self)
        #else
        return String(decoding: data, as: UTF8.self)
        #endif
    }

    /// A path printed by 7-Zip with "/" between its components.
    static func fromTool(_ path: String) -> String {
        #if os(Windows)
        return path.replacingOccurrences(of: "\\", with: "/")
        #else
        return path
        #endif
    }

    /// A path relative to the working directory, written the way 7-Zip reads it in a list file.
    static func forTool(_ path: String) -> String {
        #if os(Windows)
        return path.replacingOccurrences(of: "/", with: "\\")
        #else
        return path
        #endif
    }
}
