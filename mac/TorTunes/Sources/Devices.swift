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

struct CreatedDevice: Decodable, Sendable { let id: String }

struct PlanSummary: Decodable, Sendable {
    let connected: Bool
    let changes: Bool?
    let fits: Bool?
    let add: Int?, replace: Int?, updateTags: Int?, move: Int?, repair: Int?, delete: Int?, unchanged: Int?
    let totalBytes: Int?, freeBytes: Int?, otherBytes: Int?, keptBytes: Int?, toAddBytes: Int?, toRemoveBytes: Int?, projectedFree: Int?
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
    /// "Add sync preset…": pick a folder or a disk to sync to. Nothing is written there until a sync is started (and sync is not built yet).
    func addDevice() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true; panel.canChooseFiles = false; panel.canCreateDirectories = true
        panel.message = "Choose the card or folder this preset syncs to"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        Task {
            do {
                let made = try await host.call("devices.create", ["name": url.lastPathComponent, "folder": url.path, "all": true], as: CreatedDevice.self)
                await loadDevices(); page = "device:" + made.id
            } catch { problem = error.localizedDescription }
        }
    }
    var currentDevice: DeviceRow? { devices.first { $0.tag == page } }
}

/// A sync preset as a device. For now it shows where it syncs to and whether it is plugged in; the contents, selection and
/// Sync button follow (see MAC-PLAN).
struct DeviceView: View {
    @Environment(LibraryModel.self) private var library
    let device: DeviceRow
    @State private var plan: PlanSummary?

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(device.name).font(.system(size: 40, weight: .bold)).tracking(-0.8)
            HStack(spacing: 8) {
                Circle().fill(device.connected ? Color.green : Color.secondary).frame(width: 8, height: 8)
                Text(device.chosen ? (device.connected ? "Connected" : "Not connected") : device.where).foregroundStyle(.secondary)
                if device.chosen { Text("· " + device.where).foregroundStyle(.secondary) }
            }
            if let plan, plan.connected, let total = plan.totalBytes, total > 0 {
                StorageBar(plan: plan, total: total).frame(maxWidth: 520)
                Text(summary(plan)).font(.callout).foregroundStyle(.secondary)
                if plan.fits == false { Text("The songs don't fit on this device.").foregroundStyle(.red) }
            }
            Text("Syncing from the Mac isn't built yet.").foregroundStyle(.tertiary).padding(.top, 8)
            Spacer()
        }
        .padding(24).frame(maxWidth: .infinity, alignment: .leading)
        .task(id: device.connected) { plan = device.connected ? try? await library.host.call("devices.plan", ["id": device.id], as: PlanSummary.self) : nil }
    }

    private func summary(_ p: PlanSummary) -> String {
        guard p.changes == true else { return "Up to date." }
        let parts = [("to add", p.add), ("to replace", p.replace), ("tag updates", p.updateTags), ("to move", p.move), ("to repair", p.repair), ("to remove", p.delete)]
            .compactMap { label, n in (n ?? 0) > 0 ? "\(n!) \(label)" : nil }
        return parts.joined(separator: " · ") + " · \(bytes(p.freeBytes ?? 0)) free now, \(bytes(p.projectedFree ?? 0)) after"
    }

    private func bytes(_ n: Int) -> String { ByteCountFormatter.string(fromByteCount: Int64(n), countStyle: .file) }
}

/// The storage bar of SPEC §7.2: other files, music already synced, to be added, free after the sync.
private struct StorageBar: View {
    let plan: PlanSummary
    let total: Int

    var body: some View {
        let parts: [(Color, Int)] = [(.gray.opacity(0.55), plan.otherBytes ?? 0), (Color.amberFill.opacity(0.6), plan.keptBytes ?? 0),
                                     (Color.amberFill, plan.toAddBytes ?? 0)]
        GeometryReader { geo in
            HStack(spacing: 0) {
                ForEach(0..<parts.count, id: \.self) { i in Rectangle().fill(parts[i].0).frame(width: geo.size.width * CGFloat(parts[i].1) / CGFloat(total)) }
                Spacer(minLength: 0)
            }
            .background(RoundedRectangle(cornerRadius: 4).fill(.quaternary)).clipShape(RoundedRectangle(cornerRadius: 4))
        }
        .frame(height: 10)
    }
}
