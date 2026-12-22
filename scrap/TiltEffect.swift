import SwiftUI
import Combine

/// Watches Low Power Mode so the tilt can switch itself off.
@MainActor
final class PowerConditions: ObservableObject {
    static let shared = PowerConditions()

    @Published private(set) var isLowPowerMode = ProcessInfo.processInfo.isLowPowerModeEnabled
    private var observer: NSObjectProtocol?

    private init() {
        observer = NotificationCenter.default.addObserver(forName: .NSProcessInfoPowerStateDidChange, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.isLowPowerMode = ProcessInfo.processInfo.isLowPowerModeEnabled }
        }
    }
}

private struct TiltEffect: ViewModifier {
    let cornerRadius: CGFloat
    @AppStorage("tiltArtwork") private var tiltSetting = true
    @ObservedObject private var power = PowerConditions.shared
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var enabled: Bool { tiltSetting && !power.isLowPowerMode && !reduceMotion }

    func body(content: Content) -> some View {
        if enabled {
            TiltingContent(cornerRadius: cornerRadius) { content }
        } else {
            content
                .clipShape(RoundedRectangle(cornerRadius: cornerRadius))
                .shadow(color: .black.opacity(0.15), radius: 12, y: 6)
        }
    }
}

/// The Mac has no motion sensors, so the artwork turns toward the pointer while it's over
/// the artwork and settles flat when the pointer leaves.
private struct TiltingContent<Content: View>: View {
    let cornerRadius: CGFloat
    @ViewBuilder let content: Content
    @State private var pitch: Double = 0
    @State private var roll: Double = 0

    private var maxAngle: Double { 12 }

    var body: some View {
        content
            .overlay {
                LinearGradient(colors: [.white.opacity(0.22), .clear, .clear],
                               startPoint: UnitPoint(x: 0.5 - roll / 24, y: 0.5 - pitch / 24 - 0.5),
                               endPoint: UnitPoint(x: 0.5 - roll / 24 + 0.6, y: 0.5 - pitch / 24 + 0.6))
                    .blendMode(.plusLighter)
                    .opacity(pitch == 0 && roll == 0 ? 0 : 1)
                    .allowsHitTesting(false)
            }
            .clipShape(RoundedRectangle(cornerRadius: cornerRadius))
            .shadow(color: .black.opacity(0.18), radius: 14, x: -roll * 0.6, y: 6 + pitch * 0.4)
            .rotation3DEffect(.degrees(pitch), axis: (x: 1, y: 0, z: 0), perspective: 0.6)
            .rotation3DEffect(.degrees(roll), axis: (x: 0, y: 1, z: 0), perspective: 0.6)
            // Laid out in the untilted frame (rotation doesn't move layout), so the hover area
            // stays still while the artwork turns underneath it.
            .overlay {
                GeometryReader { proxy in
                    Color.clear
                        .contentShape(Rectangle())
                        .onContinuousHover { phase in
                            switch phase {
                            case .active(let location):
                                let x = (location.x / max(1, proxy.size.width)) * 2 - 1
                                let y = (location.y / max(1, proxy.size.height)) * 2 - 1
                                withAnimation(.interactiveSpring(response: 0.25, dampingFraction: 0.85)) {
                                    roll = max(-1, min(1, x)) * maxAngle
                                    pitch = -max(-1, min(1, y)) * maxAngle
                                }
                            case .ended:
                                withAnimation(.spring(response: 0.5, dampingFraction: 0.7)) {
                                    roll = 0
                                    pitch = 0
                                }
                            }
                        }
                }
            }
    }
}

extension View {
    /// Clips to a rounded rectangle, adds the artwork shadow, and turns the view in 3D toward
    /// the pointer. Off when the setting is off, in Low Power Mode, or with Reduce Motion.
    func tiltingArtwork(cornerRadius: CGFloat = 12) -> some View {
        modifier(TiltEffect(cornerRadius: cornerRadius))
    }
}
