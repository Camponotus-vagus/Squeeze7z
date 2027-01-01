import Foundation
#if os(Windows)
import WinSDK
#endif

/// What a command-line front end needs from the operating system.
public enum HostProcess {
    /// Call once at start. On Windows the console reads the output as UTF-8, and the process joins a job object that
    /// Windows closes with it: whatever ends this process, its 7-Zip children end too.
    public static func prepare() {
        #if os(Windows)
        _ = SetConsoleOutputCP(65001)
        guard let job = CreateJobObjectW(nil, nil) else { return }
        var limits = JOBOBJECT_EXTENDED_LIMIT_INFORMATION()
        limits.BasicLimitInformation.LimitFlags = 0x2000   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        let size = DWORD(MemoryLayout<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>.size)
        if SetInformationJobObject(job, JobObjectExtendedLimitInformation, &limits, size) {
            _ = AssignProcessToJobObject(job, GetCurrentProcess())
        }
        // The handle stays open on purpose: closing it would end the process.
        #endif
    }

    /// The file named by a command-line argument.
    public static func url(forArgument path: String, isDirectory: Bool = false) -> URL {
        #if os(Windows)
        let text = WindowsFS.absolute(path)
        #else
        let text = path
        #endif
        return isDirectory ? URL(fileURLWithPath: text, isDirectory: true) : URL(fileURLWithPath: text)
    }

    /// The path of `url` as the system writes it (backslashes on Windows).
    public static func displayPath(_ url: URL) -> String { url.nativePath }

    /// Blocks until standard input is closed, ignoring what arrives on it. Reads the descriptor directly: a thread
    /// waiting inside the C library's stdin would hold its lock and block `exit`.
    public static func waitForStandardInputToClose() {
        var buffer = [UInt8](repeating: 0, count: 256)
        #if os(Windows)
        guard let input = GetStdHandle(DWORD(bitPattern: -10)), input != INVALID_HANDLE_VALUE else { return }   // STD_INPUT_HANDLE
        while true {
            var count: DWORD = 0
            guard ReadFile(input, &buffer, DWORD(buffer.count), &count, nil), count > 0 else { return }
        }
        #else
        while true {
            let count = read(0, &buffer, buffer.count)
            if count > 0 || (count < 0 && errno == EINTR) { continue }
            return
        }
        #endif
    }

    #if os(Windows)
    /// Calls `handler` for Ctrl-C, Ctrl-Break, a closing console and the end of the session. A second Ctrl-C ends the
    /// process at once.
    public static func onInterrupt(_ handler: @escaping @Sendable () -> Void) {
        Interrupt.shared.install(handler)
        _ = SetConsoleCtrlHandler({ event in
            guard Interrupt.shared.fire() else { return false }
            // For the other events Windows ends the process as soon as this returns: leave time to clean up.
            if event >= 2 { Sleep(4500) }
            return true
        }, true)
    }

    private final class Interrupt: @unchecked Sendable {
        static let shared = Interrupt()
        private let lock = NSLock()
        private var handler: (@Sendable () -> Void)?
        private var fired = false

        func install(_ handler: @escaping @Sendable () -> Void) {
            lock.lock(); defer { lock.unlock() }
            self.handler = handler
        }

        /// False when it has fired before.
        func fire() -> Bool {
            lock.lock()
            let first = !fired
            fired = true
            let action = handler
            lock.unlock()
            if first { action?() }
            return first
        }
    }
    #endif
}
