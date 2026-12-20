import SwiftUI
import CoreMotion
import Combine

/// Reads device motion while a tilting view is on screen and reports how far the phone has
/// been turned away from the way it's being held. The resting position slowly follows the
/// phone, so the artwork settles flat again whatever angle it's held at.
@MainActor
final class TiltMotion: ObservableObject {
    static let shared = TiltMotion()

    @Published private(set) var pitch: Double = 0
    @Published private(set) var roll: Double = 0

    private let manager = CMMotionManager()
    private var users = 0
    private var basePitch: Double?
    private var baseRoll: Double = 0

    private static let maxAngle = 14.0
    private static let recenterRate = 0.02

    func start() {
        users += 1
        guard users == 1, manager.isDeviceMotionAvailable else { return }
        manager.deviceMotionUpdateInterval = 1 / 60
        manager.startDeviceMotionUpdates(to: .main) { [weak self] motion, _ in
            guard let motion else { return }
            MainActor.assumeIsolated { self?.update(motion.attitude) }
        }
    }

    func stop() {
        users = max(0, users - 1)
        guard users == 0 else { return }
        manager.stopDeviceMotionUpdates()
        basePitch = nil
        pitch = 0
        roll = 0
    }

    private func update(_ attitude: CMAttitude) {
        let currentPitch = attitude.pitch * 180 / .pi
        let currentRoll = attitude.roll * 180 / .pi
        guard let base = basePitch else {
            basePitch = currentPitch
            baseRoll = currentRoll
            return
        }
        let newBasePitch = base + (currentPitch - base) * Self.recenterRate
        baseRoll += Self.angleDelta(currentRoll, baseRoll) * Self.recenterRate
        basePitch = newBasePitch
        pitch = Self.clamp(currentPitch - newBasePitch)
        roll = Self.clamp(Self.angleDelta(currentRoll, baseRoll))
    }

    /// Roll wraps at ±180°, so take the short way round.
    private static func angleDelta(_ a: Double, _ b: Double) -> Double {
        var delta = a - b
        if delta > 180 { delta -= 360 }
        if delta < -180 { delta += 360 }
        return delta
    }

    private static func clamp(_ value: Double) -> Double {
        min(max(value, -maxAngle), maxAngle)
    }
}

private struct TiltEffect: ViewModifier {
    let cornerRadius: CGFloat
    @AppStorage("tiltArtwork") private var tiltSetting = true
    @ObservedObject private var conditions = DeviceConditions.shared
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var enabled: Bool { tiltSetting && !conditions.isLowPowerMode && !reduceMotion }

    func body(content: Content) -> some View {
        if enabled {
            TiltingContent(cornerRadius: cornerRadius) { content }
        } else {
            content
                .clipShape(.rect(cornerRadius: cornerRadius))
                .shadow(color: .black.opacity(0.15), radius: 12, y: 6)
        }
    }
}

private struct TiltingContent<Content: View>: View {
    let cornerRadius: CGFloat
    @ViewBuilder let content: Content
    @ObservedObject private var motion = TiltMotion.shared

    var body: some View {
        content
            .overlay {
                // Soft glare that slides across the cover as it turns.
                LinearGradient(colors: [.white.opacity(0.22), .clear, .clear],
                               startPoint: UnitPoint(x: 0.5 - motion.roll / 28, y: 0.5 - motion.pitch / 28 - 0.5),
                               endPoint: UnitPoint(x: 0.5 - motion.roll / 28 + 0.6, y: 0.5 - motion.pitch / 28 + 0.6))
                    .blendMode(.plusLighter)
                    .allowsHitTesting(false)
            }
            .clipShape(.rect(cornerRadius: cornerRadius))
            .shadow(color: .black.opacity(0.18), radius: 14, x: -motion.roll * 0.6, y: 6 + motion.pitch * 0.4)
            .rotation3DEffect(.degrees(motion.pitch), axis: (x: 1, y: 0, z: 0), perspective: 0.6)
            .rotation3DEffect(.degrees(motion.roll), axis: (x: 0, y: 1, z: 0), perspective: 0.6)
            .animation(.interactiveSpring(response: 0.25, dampingFraction: 0.85), value: motion.pitch)
            .animation(.interactiveSpring(response: 0.25, dampingFraction: 0.85), value: motion.roll)
            .onAppear { motion.start() }
            .onDisappear { motion.stop() }
    }
}

extension View {
    /// Clips to a rounded rectangle, adds the artwork shadow, and turns the view in 3D as the
    /// phone is tilted. Off when the setting is off, in Low Power Mode, or with Reduce Motion.
    func tiltingArtwork(cornerRadius: CGFloat = 12) -> some View {
        modifier(TiltEffect(cornerRadius: cornerRadius))
    }
}
