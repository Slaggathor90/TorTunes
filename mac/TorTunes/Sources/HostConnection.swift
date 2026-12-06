import Foundation

/// A message from the helper that is not an answer: "the library changed", "scan progress".
struct HostEvent: Sendable {
    let name: String
    let data: [String: any Sendable]
}

enum HostError: LocalizedError {
    case notFound, stopped, failed(String)
    var errorDescription: String? {
        switch self {
        case .notFound: "The engine helper is missing from the app. Rebuild TorTunes."
        case .stopped: "The engine helper stopped."
        case .failed(let message): message
        }
    }
}

/// Runs the C# engine as a helper program and talks to it in JSON lines (BRIDGE.md).
actor HostConnection {
    nonisolated let events: AsyncStream<HostEvent>
    private let eventSink: AsyncStream<HostEvent>.Continuation
    private var process: Process?
    private var input: FileHandle?
    private var nextId = 1
    private var waiting: [Int: CheckedContinuation<Data, any Error>] = [:]

    init() {
        (events, eventSink) = AsyncStream.makeStream()
    }

    func start() throws {
        let process = Process()
        if let dll = ProcessInfo.processInfo.environment["TORTUNES_HOST_DLL"] { // development: run a build made with dotnet build
            process.executableURL = URL(fileURLWithPath: "/usr/local/share/dotnet/dotnet")
            process.arguments = [dll]
        } else {
            let exe = Bundle.main.bundleURL.appending(path: "Contents/Resources/host/TorTunesHost")
            guard FileManager.default.isExecutableFile(atPath: exe.path) else { throw HostError.notFound }
            process.executableURL = exe
        }
        let toHelper = Pipe(), fromHelper = Pipe()
        process.standardInput = toHelper
        process.standardOutput = fromHelper
        process.standardError = Self.logFile() // an unread pipe would fill up and freeze the helper
        process.terminationHandler = { [weak self] _ in Task { await self?.helperEnded() } }
        try process.run()
        self.process = process
        input = toHelper.fileHandleForWriting

        let output = fromHelper.fileHandleForReading
        Task { [weak self] in
            do { for try await line in output.bytes.lines { await self?.received(line) } } catch {}
            await self?.helperEnded()
        }
    }

    /// Asks the helper something and waits for the answer: the JSON the method returned (`null` if nothing).
    func call(_ method: String, _ params: [String: any Sendable] = [:]) async throws -> Data {
        guard let input else { throw HostError.stopped }
        let id = nextId
        nextId += 1
        let request: [String: Any] = ["id": id, "method": method, "params": params]
        var data = try JSONSerialization.data(withJSONObject: request)
        data.append(0x0A)
        return try await withCheckedThrowingContinuation { continuation in
            waiting[id] = continuation
            do { try input.write(contentsOf: data) } catch {
                waiting[id] = nil
                continuation.resume(throwing: HostError.stopped)
            }
        }
    }

    /// Like `call`, decoded into a Swift type.
    func call<T: Decodable & Sendable>(_ method: String, _ params: [String: any Sendable] = [:], as type: T.Type) async throws -> T {
        try JSONDecoder().decode(T.self, from: try await call(method, params))
    }

    private func received(_ line: String) {
        guard let object = try? JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any] else { return }
        if let id = object["id"] as? Int, let continuation = waiting.removeValue(forKey: id) {
            if let message = object["error"] as? String { continuation.resume(throwing: HostError.failed(message)) }
            else {
                let result = (try? JSONSerialization.data(withJSONObject: object["result"] ?? NSNull(), options: .fragmentsAllowed)) ?? Data("null".utf8)
                continuation.resume(returning: result)
            }
        } else if let name = object["event"] as? String {
            eventSink.yield(HostEvent(name: name, data: (object["data"] as? [String: any Sendable]) ?? [:]))
        }
    }

    private func helperEnded() {
        for continuation in waiting.values { continuation.resume(throwing: HostError.stopped) }
        waiting = [:]
        input = nil
        eventSink.yield(HostEvent(name: "host.stopped", data: [:]))
    }

    private static func logFile() -> FileHandle? {
        let folder = FileManager.default.urls(for: .libraryDirectory, in: .userDomainMask)[0].appending(path: "Logs/TorTunes")
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let file = folder.appending(path: "host.log")
        if !FileManager.default.fileExists(atPath: file.path) { FileManager.default.createFile(atPath: file.path, contents: nil) }
        let handle = try? FileHandle(forWritingTo: file)
        _ = try? handle?.seekToEnd()
        return handle
    }
}
