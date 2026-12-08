import Foundation
import AudioToolbox
import os

// Sample-accurate gains applied on the render thread (v0.10.55 parity: Windows ramps crossfades and the sleep fade
// per sample). Node volumes change in steps and can be heard as zipper noise; these do not.
// Main thread → render thread hand-off uses a heap lock that the render thread only try-locks.

/// One crossfade side, attached as a post-render notify on a player pair's gain unit.
public final class SampleFader: @unchecked Sendable {
    public enum Direction { case unity, fadeIn, fadeOut }
    private let lock: UnsafeMutablePointer<os_unfair_lock>
    private var pending: (Direction, Int)?
    // Render-thread state.
    private var direction: Direction = .unity
    private var total = 1, done = 0
    public init() { lock = .allocate(capacity: 1); lock.initialize(to: os_unfair_lock()) }
    deinit { lock.deinitialize(count: 1); lock.deallocate() }

    /// Main thread: start a ramp of `frames` frames from the next render, or return to unity.
    public func start(_ direction: Direction, frames: Int) {
        os_unfair_lock_lock(lock); pending = (direction, max(1, frames)); os_unfair_lock_unlock(lock)
    }
    /// Equal-gain curve: fade-in sin² at the centre of each frame; fade-out is its complement, so both add up to one.
    @inline(__always) public static func fadeIn(_ frame: Int, _ frames: Int) -> Double {
        let s = sin((Double(frame) + 0.5) / Double(frames) * Double.pi / 2); return s * s
    }
    public func process(_ abl: UnsafeMutableAudioBufferListPointer, frames: Int) {
        if os_unfair_lock_trylock(lock) {
            if let (d, n) = pending { direction = d; total = n; done = 0; pending = nil }
            os_unfair_lock_unlock(lock)
        }
        guard direction != .unity, frames > 0 else { return }   // unity: samples pass untouched (bit-perfect)
        let planar = abl.count >= 2
        let channels = planar ? abl.count : Int(abl.first?.mNumberChannels ?? 1)
        for f in 0..<frames {
            let i = min(done + f, total)
            let up = i >= total ? 1 : Self.fadeIn(i, total)
            let g = Float(direction == .fadeIn ? up : 1 - up)
            if planar { for c in 0..<channels { abl[c].mData?.assumingMemoryBound(to: Float.self)[f] *= g } }
            else if let p = abl[0].mData?.assumingMemoryBound(to: Float.self) { for c in 0..<channels { p[f * channels + c] *= g } }
        }
        done = min(total, done + frames)
        // A finished fade-in returns to unity so later samples are exact; a finished fade-out stays silent.
        if direction == .fadeIn && done >= total { direction = .unity }
    }

    public static func install(_ fader: SampleFader, on unit: AudioUnit) {
        AudioUnitAddRenderNotify(unit, { ref, flags, _, _, frames, data in
            guard flags.pointee.contains(.unitRenderAction_PostRender), let data else { return noErr }
            Unmanaged<SampleFader>.fromOpaque(ref).takeUnretainedValue().process(UnsafeMutableAudioBufferListPointer(data), frames: Int(frames))
            return noErr
        }, Unmanaged.passUnretained(fader).toOpaque())
    }
}

/// Stream gain for the sleep timer, ramped linearly per sample to each new target over `rampFrames`.
/// At unity with a unity target it does nothing, so the output stays bit-perfect.
public final class OutputGain: @unchecked Sendable {
    private let lock: UnsafeMutablePointer<os_unfair_lock>
    private var pendingTarget: Double?
    private var target = 1.0, current = 1.0, step = 0.0
    public var rampFrames = 4800
    public init() { lock = .allocate(capacity: 1); lock.initialize(to: os_unfair_lock()) }
    deinit { lock.deinitialize(count: 1); lock.deallocate() }
    public func setTarget(_ value: Double) {
        os_unfair_lock_lock(lock); pendingTarget = max(0, min(1, value)); os_unfair_lock_unlock(lock)
    }
    public var currentGain: Double { current }
    public func process(_ abl: UnsafeMutableAudioBufferListPointer, frames: Int) {
        if os_unfair_lock_trylock(lock) {
            if let t = pendingTarget { target = t; step = (target - current) / Double(max(1, rampFrames)); pendingTarget = nil }
            os_unfair_lock_unlock(lock)
        }
        if current == 1 && target == 1 { return }
        let planar = abl.count >= 2
        let channels = planar ? abl.count : Int(abl.first?.mNumberChannels ?? 1)
        for f in 0..<frames {
            if current != target {
                current += step
                if (step > 0 && current >= target) || (step < 0 && current <= target) || step == 0 { current = target }
            }
            let g = Float(current)
            if planar { for c in 0..<channels { abl[c].mData?.assumingMemoryBound(to: Float.self)[f] *= g } }
            else if let p = abl[0].mData?.assumingMemoryBound(to: Float.self) { for c in 0..<channels { p[f * channels + c] *= g } }
        }
    }
}
