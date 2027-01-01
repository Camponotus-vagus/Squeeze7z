import Foundation
import Squeeze7zCore

/// Writes `value` as one line of JSON on standard output.
func writeLine(_ value: some Encodable) {
    let encoder = JSONEncoder()
    encoder.outputFormatting = [.withoutEscapingSlashes]
    guard var data = try? encoder.encode(value) else { return }
    data.append(0x0A)
    OutputLock.shared.write(data)
}

/// Events arrive from several threads; each line goes out whole.
final class OutputLock: @unchecked Sendable {
    static let shared = OutputLock()
    private let lock = NSLock()

    func write(_ data: Data) {
        lock.lock(); defer { lock.unlock() }
        try? FileHandle.standardOutput.write(contentsOf: data)
    }
}

/// The running job, for the threads that may cancel it.
final class JobHolder: @unchecked Sendable {
    static let shared = JobHolder()
    private let lock = NSLock()
    private var task: Task<Int32, Never>?
    private var cancelled = false

    func set(_ task: Task<Int32, Never>) {
        lock.lock()
        self.task = task
        let late = cancelled
        lock.unlock()
        if late { task.cancel() }
    }

    func cancel() {
        lock.lock()
        cancelled = true
        let running = task
        lock.unlock()
        running?.cancel()
    }
}

/// One line of `--events`. Keys without a value are left out.
struct EventLine: Encodable {
    struct Group: Encodable {
        var id: String
        var category: String
        var files: Int
        var bytes: Int64
        var method: String
    }

    var event: String
    var phase: String?
    var step: String?
    var name: String?
    var message: String?
    var code: String?
    var done: Int?
    var total: Int?
    var fraction: Double?
    var filesDone: Int?
    var filesTotal: Int?
    var currentFile: String?
    var estimatedSaving: Double?
    var outcome: String?
    var source: String?
    var output: String?
    var format: String?
    var originalBytes: Int64?
    var optimizedBytes: Int64?
    var savedBytes: Int64?
    var seconds: Double?
    var strategy: String?
    var trialCount: Int?
    var groups: [Group]?

    private init(event: String) { self.event = event }

    init(_ event: OptimizationEvent) {
        switch event {
        case .phase(let p):
            self.init(event: "phase")
            phase = p.rawValue
            name = p.displayName
        case .trialProgress(let d, let t):
            self.init(event: "trials")
            done = d
            total = t
        case .log(let text):
            self.init(event: "log")
            message = text
        case .stepProgress(let p):
            self.init(event: "step")
            step = p.step.rawValue
            name = p.step.displayName
            fraction = p.fraction
            filesDone = p.filesDone
            filesTotal = p.filesTotal
            currentFile = p.currentFile
            estimatedSaving = p.estimatedSaving
        }
    }

    init(_ r: OptimizationResult) {
        self.init(event: "result")
        outcome = r.outcome.rawValue
        source = HostProcess.displayPath(r.sourceURL)
        output = r.outputURL.map { HostProcess.displayPath($0) }
        format = r.sourceFormat
        originalBytes = r.originalBytes
        optimizedBytes = r.optimizedBytes
        savedBytes = r.savedBytes
        seconds = r.duration
        strategy = r.strategy
        trialCount = r.trialCount
        groups = r.groups.map {
            Group(id: $0.group.id, category: $0.group.category.rawValue, files: $0.group.files.count,
                  bytes: $0.group.totalBytes, method: $0.winner.description)
        }
    }

    static func failure(_ error: any Error) -> EventLine {
        var line = EventLine(event: "error")
        switch error as? OptimizerError {
        case .cancelled?: line.code = "cancelled"
        case .encrypted?: line.code = "encrypted"
        default: line.code = "failed"
        }
        line.message = error.localizedDescription
        return line
    }

    func send() { writeLine(self) }
}
