import SwiftUI

struct DeviceRow: Decodable, Identifiable, Sendable, Hashable {
    let id: String
    let name: String
    let connected: Bool
    let chosen: Bool
    let `where`: String
    let syncing: Bool
    var tag: String { "device:" + id }
}

struct VolumeRow: Decodable, Identifiable, Sendable, Hashable {
    let id: String
    let label: String
    let path: String
    let removable: Bool
    let totalBytes: Int
    let freeBytes: Int
    let format: String
}

extension LibraryModel {
    func loadDevices() async { devices = (try? await host.call("devices.list", as: [DeviceRow].self)) ?? [] }
    var currentDevice: DeviceRow? { devices.first { $0.tag == page } }
}

/// A sync preset as a device. For now it shows where it syncs to and whether it is plugged in; the contents, selection and
/// Sync button follow (see MAC-PLAN).
struct DeviceView: View {
    @Environment(LibraryModel.self) private var library
    let device: DeviceRow
    @State private var volumes: [VolumeRow] = []

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(device.name).font(.system(size: 40, weight: .bold)).tracking(-0.8)
            HStack(spacing: 8) {
                Circle().fill(device.connected ? Color.green : Color.secondary).frame(width: 8, height: 8)
                Text(device.chosen ? (device.connected ? "Connected" : "Not connected") : device.where).foregroundStyle(.secondary)
                if device.chosen { Text("· " + device.where).foregroundStyle(.secondary) }
            }
            if let volume = volumes.first(where: { device.where == $0.label || device.where == $0.path }) {
                ProgressView(value: Double(volume.totalBytes - volume.freeBytes), total: Double(max(1, volume.totalBytes))).tint(Color.amberFill).frame(maxWidth: 420)
                Text("\(bytes(volume.freeBytes)) free of \(bytes(volume.totalBytes)) · \(volume.format)").font(.callout).foregroundStyle(.secondary)
            }
            Text("Syncing from the Mac isn't built yet.").foregroundStyle(.tertiary).padding(.top, 8)
            Spacer()
        }
        .padding(24).frame(maxWidth: .infinity, alignment: .leading)
        .task(id: device.connected) { volumes = (try? await library.host.call("devices.volumes", as: [VolumeRow].self)) ?? [] }
    }

    private func bytes(_ n: Int) -> String { ByteCountFormatter.string(fromByteCount: Int64(n), countStyle: .file) }
}
