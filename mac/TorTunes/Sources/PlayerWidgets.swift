import SwiftUI

/// Three bars jumping up and down next to the song that is playing; standing still and low while paused.
struct PlayingBars: View {
    let animating: Bool
    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 30, paused: !animating)) { context in
            let t = context.date.timeIntervalSinceReferenceDate
            HStack(alignment: .bottom, spacing: 2) {
                ForEach(0..<3, id: \.self) { i in
                    let wave = animating ? (sin(t * (5.0 + Double(i) * 1.7) + Double(i) * 2.1) + 1) / 2 : 0
                    RoundedRectangle(cornerRadius: 1).frame(width: 3, height: 3 + 9 * wave)
                }
            }
            .frame(width: 13, height: 12, alignment: .bottom)
        }
        .foregroundStyle(Color.amberText)
        .accessibilityLabel(animating ? "Playing" : "Paused")
    }
}

/// The song's waveform as the seek bar, as on Windows: a thin rounded bar per peak on a baseline, the played part amber, the
/// rest faint; hovering lights up the stretch you would skip; click or drag to seek (the song jumps when you let go);
/// left/right arrows step 5 seconds. With no waveform data it is a low flat wave, so seeking still works.
struct WaveformSeekBar: View {
    let levels: [Float]
    let progress: Double
    let duration: Double
    let onScrub: (Double?) -> Void
    let onSeek: (Double) -> Void

    @State private var drag: Double?
    @State private var hover: Double?
    @State private var grow = 1.0

    var body: some View {
        GeometryReader { geo in
            let w = geo.size.width, h = geo.size.height
            let shown = drag ?? progress
            ZStack {
                wave(width: w, height: h, color: Color.primary.opacity(0.25))
                wave(width: w, height: h, color: Color.amberFill).mask(alignment: .leading) { Rectangle().frame(width: w * shown) }
                if drag == nil, let at = hover {
                    let from = min(at, progress), to = max(at, progress)
                    wave(width: w, height: h, color: Color.primary.opacity(at >= progress ? 0.2 : 0.3))
                        .mask(alignment: .leading) { Rectangle().frame(width: w * (to - from)).offset(x: w * from) }
                }
            }
            .scaleEffect(y: grow, anchor: UnitPoint(x: 0.5, y: 0.75))
            .contentShape(Rectangle())
            .onContinuousHover { phase in
                switch phase { case .active(let p): hover = fraction(p.x, w); case .ended: hover = nil }
            }
            .gesture(DragGesture(minimumDistance: 0)
                .onChanged { v in let f = fraction(v.location.x, w); drag = f; onScrub(f) }
                .onEnded { v in let f = fraction(v.location.x, w); drag = nil; onScrub(nil); onSeek(f) })
        }
        .frame(height: 36)
        .focusable()
        .onKeyPress(.leftArrow) { step(-5) }
        .onKeyPress(.rightArrow) { step(5) }
        .onChange(of: levels) {
            grow = 0
            withAnimation(.easeOut(duration: 0.45)) { grow = 1 }
        }
        .accessibilityLabel("Position")
    }

    private func step(_ seconds: Double) -> KeyPress.Result {
        guard duration > 0 else { return .ignored }
        onSeek(min(max(progress + seconds / duration, 0), 1))
        return .handled
    }

    private func fraction(_ x: CGFloat, _ w: CGFloat) -> Double { w > 0 ? Double(min(max(x / w, 0), 1)) : 0 }

    /// The wave is half the control's height, centred, like the JM21 player; the full height still takes clicks.
    private func wave(width w: CGFloat, height h: CGFloat, color: Color) -> some View {
        Canvas { context, size in
            let n = max(levels.count, 2)
            let maxH = size.height / 2, base = (size.height + maxH) / 2, minH: CGFloat = 2
            let barW = size.width / CGFloat(n) * 0.6
            let step = (size.width - barW) / CGFloat(n - 1)
            for i in 0..<levels.count {
                let barH = minH + (maxH - minH) * CGFloat(levels[i])
                let rect = CGRect(x: CGFloat(i) * step, y: base - barH, width: barW, height: barH)
                context.fill(Path(roundedRect: rect, cornerRadius: barW / 2), with: .color(color))
            }
        }
        .frame(width: w, height: h)
    }
}
