import SwiftUI

/// The play button (Windows: RecordSpin.cs): an outlined triangle that turns like a record at 33⅓ rpm while a song plays, spins up
/// smoothly, and on pause glides to a stop with one point facing right. No pause icon.
final class RecordSpin {
    private let speed = 200.0, spinUp = 0.35, minGlideSpeed = 150.0, symmetry = 120.0, minGlide = 40.0
    private(set) var angle = 0.0
    private var current = 0.0
    private var brake: Double?
    private var target = 0.0
    private var last: Date?
    var playing = false { didSet { if playing != oldValue { brake = nil } } }
    var atRest: Bool { !playing && current <= 0 && brake == nil && angle.truncatingRemainder(dividingBy: symmetry) == 0 }

    func step(_ now: Date) {
        let dt = min(last.map { now.timeIntervalSince($0) } ?? 0, 0.1)
        last = now
        guard dt > 0 else { return }
        if playing {
            current += (speed - current) * (1 - exp(-dt / spinUp))
            angle = (angle + current * dt).truncatingRemainder(dividingBy: 360)
            return
        }
        if atRest { last = nil; return }
        if brake == nil {
            current = max(current, minGlideSpeed)
            target = (floor(angle / symmetry) + 1) * symmetry
            if target - angle < minGlide { target += symmetry }
            brake = current * current / (2 * (target - angle))
        }
        current -= brake! * dt
        let next = angle + max(current, 0) * dt
        if current <= 0 || next >= target { angle = target.truncatingRemainder(dividingBy: 360); current = 0; brake = nil; last = nil }
        else { angle = next }
    }
}

struct RecordPlayButton: View {
    let playing: Bool
    var size: CGFloat = 44
    var action: () -> Void
    @State private var spin = RecordSpin()
    @State private var moving = false

    var body: some View {
        Button(action: action) {
            TimelineView(.animation(paused: !moving)) { context in
                let _ = spin.step(context.date)
                Canvas { ctx, canvas in
                    let k = canvas.width / 18
                    var path = Path()
                    path.move(to: CGPoint(x: 5.53 * k, y: 3 * k)); path.addLine(to: CGPoint(x: 15.93 * k, y: 9 * k)); path.addLine(to: CGPoint(x: 5.53 * k, y: 15 * k)); path.closeSubpath()
                    ctx.translateBy(x: canvas.width / 2, y: canvas.height / 2)
                    ctx.rotate(by: .degrees(spin.angle))
                    ctx.translateBy(x: -canvas.width / 2, y: -canvas.height / 2)
                    ctx.stroke(path, with: .color(Color.onAmber), style: StrokeStyle(lineWidth: 1.25 * k * 1.3, lineJoin: .round))
                }
                .frame(width: size * 0.42, height: size * 0.42)
                .onChange(of: spin.atRest) { _, rest in if rest { moving = false } }
            }
            .frame(width: size, height: size)
            .background(Circle().fill(Color.amberFill))
        }
        .buttonStyle(.plain)
        .accessibilityLabel(playing ? "Pause" : "Play")
        .help("Play/Pause (Space)")
        .onAppear { spin.playing = playing; moving = playing }
        .onChange(of: playing) { _, now in spin.playing = now; moving = true }
    }
}
