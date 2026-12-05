import test from 'node:test'
import assert from 'node:assert/strict'
import { ALARM_RING_MS, ALARM_TONE, scheduleAlarmRing } from '../lib/session-alarm-tone.ts'

// A recording stand-in for a Web Audio context: it keeps every scheduled value so the ring can be checked without
// a browser. Loudness itself is measured for real in Chromium (OfflineAudioContext); this guards the shape.
function param(initial = 0): { value: number; setValueAtTime: (v: number, t: number) => void; linearRampToValueAtTime: (v: number, t: number) => void; exponentialRampToValueAtTime: (v: number, t: number) => void; cancelScheduledValues: (t: number) => void; calls: [string, number][] } {
  const calls: [string, number][] = []
  return {
    value: initial, calls,
    setValueAtTime: (v, t) => { calls.push([`set:${v}`, t]) },
    linearRampToValueAtTime: (v, t) => { calls.push([`lin:${v}`, t]) },
    exponentialRampToValueAtTime: (v, t) => { calls.push([`exp:${v}`, t]) },
    cancelScheduledValues: (t) => { calls.push(['cancel', t]) },
  }
}
function fakeContext() {
  const osc = { type: '', frequency: param(), started: 0, stopped: 0, connect: () => undefined, start: (t: number) => { osc.started = t }, stop: (t: number) => { osc.stopped = t } }
  const filter = { type: '', frequency: param(), Q: param(), connect: () => undefined }
  const gain = { gain: param(), connect: () => undefined }
  const ctx = { currentTime: 5, destination: {}, createOscillator: () => osc, createBiquadFilter: () => filter, createGain: () => gain }
  return { ctx: ctx as unknown as BaseAudioContext, osc, filter, gain }
}

test('the alarm rings long enough to be heard, not a short blip', () => {
  assert.ok(ALARM_TONE.onSeconds >= 1, 'at least one full second of sound per ring')
  assert.equal(ALARM_RING_MS, Math.round((ALARM_TONE.onSeconds + ALARM_TONE.offSeconds) * 1000))
  assert.ok(ALARM_RING_MS <= 2000, 'rings often enough that the alarm is continuous')
})

test('the ring is loud and a siren, not a quiet sine', () => {
  const { ctx, osc, filter, gain } = fakeContext()
  scheduleAlarmRing(ctx, 5)
  assert.equal(osc.type, 'square')
  assert.ok(ALARM_TONE.peak >= 0.75, 'peak level near full scale (the old sound sat at 0.25); 0.78 measures 0.93 after the filter')
  assert.ok(gain.gain.calls.some(([v]) => v === `lin:${ALARM_TONE.peak}`), 'gain ramps to the peak')
  const highs = osc.frequency.calls.filter(([v]) => v === `exp:${ALARM_TONE.highHz}`).length
  const lows = osc.frequency.calls.filter(([v]) => v === `exp:${ALARM_TONE.lowHz}`).length
  assert.ok(highs >= 2 && lows >= 2, 'the pitch sweeps up and down across the ring')
  assert.ok(filter.frequency.value <= 3200, 'harmonics are capped so the alarm is not painful up close')
})

test('the ring is scheduled from the given moment and stops on its own', () => {
  const { ctx, osc, gain } = fakeContext()
  scheduleAlarmRing(ctx, 5)
  assert.equal(osc.started, 5)
  assert.ok(Math.abs(osc.stopped - (5 + ALARM_TONE.onSeconds + 0.02)) < 0.001)
  const last = Math.max(...gain.gain.calls.map(([, t]) => t))
  assert.ok(Math.abs(last - (5 + ALARM_TONE.onSeconds)) < 0.001)
})

test('acknowledging silences the ring at once', () => {
  const { ctx, osc, gain } = fakeContext()
  const ring = scheduleAlarmRing(ctx, 5)
  ring.stop(5.4)
  assert.ok(gain.gain.calls.some(([v, t]) => v === 'cancel' && t === 5.4), 'pending envelope is cancelled')
  assert.ok(gain.gain.calls.some(([v, t]) => v === 'lin:0' && t === 5.44), 'gain falls to zero')
  assert.ok(Math.abs(osc.stopped - 5.45) < 0.001, 'the oscillator stops')
})
