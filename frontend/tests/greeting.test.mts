import test from 'node:test'
import assert from 'node:assert/strict'
import { greetingText } from '../lib/greeting.ts'

test('welcome name wins', () => { assert.equal(greetingText({ fullName: 'زياد', welcomeName: 'زوكش' }), 'مرحبا يا زوكش') })
test('welcome name is trimmed', () => { assert.equal(greetingText({ fullName: 'محمد', welcomeName: '  جحا ' }), 'مرحبا يا جحا') })
test('empty welcome name falls back to full name', () => { assert.equal(greetingText({ fullName: 'محمد', welcomeName: '   ' }), 'أهلاً محمد') })
test('missing user gets the generic greeting', () => { assert.equal(greetingText(null), 'أهلاً بك في GHOST') })
