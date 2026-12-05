/**
 * The sound of the end-of-time alarm.
 *
 * It lives apart from the component so the exact graph can be rendered offline and measured (peak and RMS level in
 * dBFS) instead of trusting a number in the source. The venue is noisy and the staff screen sits across the room, so
 * this has to cut through game sound: a square-wave siren sweeping 700–1050 Hz at 0.85 peak, 1.2 s of sound every
 * 1.6 s, repeating until someone acknowledges the alarm.
 *
 * The previous sound was a single 880 Hz sine at 0.25 peak for 0.6 s every 1.5 s, which was lost under room noise.
 */
export const ALARM_TONE = {
  lowHz: 700,
  highHz: 1050,
  /** Seconds of sound in each ring, and the silence between rings. */
  onSeconds: 1.2,
  offSeconds: 0.4,
  /** Peak level of the ring before the room. */
  peak: 0.78,
  /** One full sweep of the siren, low to high. */
  sweepSeconds: 0.3,
  /** Cuts the highest harmonics so the alarm is sharp but not painful up close. */
  lowpassHz: 3000,
} as const

/** How often the alarm rings while it is active. */
export const ALARM_RING_MS = Math.round((ALARM_TONE.onSeconds + ALARM_TONE.offSeconds) * 1000)

export type AlarmRing = { stop: (now?: number) => void }

/**
 * Schedules one ring of the alarm on any BaseAudioContext (live AudioContext or an OfflineAudioContext used to
 * measure it) and returns a handle that can silence it at once when someone acknowledges the alarm.
 */
export function scheduleAlarmRing(ctx: BaseAudioContext, at: number): AlarmRing {
  const { lowHz, highHz, onSeconds, peak, sweepSeconds, lowpassHz } = ALARM_TONE
  const osc = ctx.createOscillator()
  const filter = ctx.createBiquadFilter()
  const gain = ctx.createGain()

  osc.type = 'square'
  // A rising and falling sweep carries over room noise far better than one steady pitch.
  osc.frequency.setValueAtTime(lowHz, at)
  for (let t = at; t + sweepSeconds <= at + onSeconds + 0.001; t += sweepSeconds) {
    const up = Math.round((t - at) / sweepSeconds) % 2 === 0
    osc.frequency.exponentialRampToValueAtTime(up ? highHz : lowHz, t + sweepSeconds)
  }

  filter.type = 'lowpass'
  filter.frequency.value = lowpassHz
  filter.Q.value = 0.7

  gain.gain.setValueAtTime(0, at)
  gain.gain.linearRampToValueAtTime(peak, at + 0.02)
  gain.gain.setValueAtTime(peak, at + onSeconds - 0.05)
  gain.gain.linearRampToValueAtTime(0, at + onSeconds)

  osc.connect(filter)
  filter.connect(gain)
  gain.connect(ctx.destination)
  osc.start(at)
  osc.stop(at + onSeconds + 0.02)

  return {
    stop(now = ctx.currentTime) {
      try {
        gain.gain.cancelScheduledValues(now)
        gain.gain.setValueAtTime(gain.gain.value, now)
        gain.gain.linearRampToValueAtTime(0, now + 0.04)
        osc.stop(now + 0.05)
      } catch { /* the ring already ended */ }
    },
  }
}
