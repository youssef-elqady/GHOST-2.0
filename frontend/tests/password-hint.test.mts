import assert from 'node:assert/strict'
import test from 'node:test'
import { readFileSync } from 'node:fs'
import { PASSWORD_HINT, PASSWORD_MAX_LENGTH, PASSWORD_MIN_LENGTH } from '../lib/password-hint.ts'

// The hint under "add employee" used to promise "12 حرفًا على الأقل مع حرف كبير وصغير ورقم ورمز". None of that was true:
// the enforced rule is 8 characters with a letter and a digit, and nothing stricter (owner's rule, 2026-12-02). These
// tests read the backend settings and fail if the hint and the rule ever drift apart again, in either direction.

const read = (relative: string) => readFileSync(new URL(relative, import.meta.url), 'utf8')
const settings = read('../../backend/src/GHOST.Infrastructure/Identity/GhostIdentityServiceCollectionExtensions.cs')
const validator = read('../../backend/src/GHOST.Infrastructure/Identity/LettersPasswordValidator.cs')
const screen = read('../components/admin-users.tsx')

function numberSetting(name: string): number {
  const found = new RegExp(`options\\.Password\\.${name}\\s*=\\s*(\\d+)`).exec(settings)
  assert.ok(found, `the backend no longer sets options.Password.${name}; this test must be updated with it`)
  return Number(found[1])
}
function boolSetting(name: string): boolean {
  const found = new RegExp(`options\\.Password\\.${name}\\s*=\\s*(true|false)`).exec(settings)
  assert.ok(found, `the backend no longer sets options.Password.${name}; this test must be updated with it`)
  return found[1] === 'true'
}

test('the hint states the minimum length the backend enforces', () => {
  const enforced = numberSetting('RequiredLength')
  assert.equal(PASSWORD_MIN_LENGTH, enforced)
  assert.ok(PASSWORD_HINT.includes(String(enforced)), `the hint does not say ${enforced}: ${PASSWORD_HINT}`)
  assert.ok(!PASSWORD_HINT.includes('12 '), 'the hint still asks for 12 characters')
})

test('the hint asks for exactly what is enforced: a letter and a digit, nothing more', () => {
  assert.equal(boolSetting('RequireDigit'), true, 'the backend no longer requires a digit; the hint must change with it')
  assert.ok(/char\.IsLetter/.test(validator), 'the letter rule moved out of LettersPasswordValidator; the hint must change with it')
  assert.ok(PASSWORD_HINT.includes('رقم'), 'the hint does not mention the required digit')
  assert.ok(PASSWORD_HINT.includes('حرف'), 'the hint does not mention the required letter')

  // Nothing stricter than that is required, so the hint must not ask for it.
  for (const [setting, phrase] of [
    ['RequireUppercase', 'حرف كبير'],
    ['RequireNonAlphanumeric', 'رمز'],
  ] as const) {
    if (!boolSetting(setting)) {
      assert.ok(PASSWORD_HINT.includes('غير مطلوبة'), `the backend does not require ${setting}, so the hint must say so: ${PASSWORD_HINT}`)
      assert.ok(!new RegExp(`(يجب|لازم).{0,20}${phrase}`).test(PASSWORD_HINT), `the hint asks for ${phrase} although the backend does not`)
    }
  }
})

test('the maximum length matches what the tools and the API accept', () => {
  assert.equal(PASSWORD_MAX_LENGTH, 128)
})

test('the screen shows the shared hint instead of a hand-written one', () => {
  assert.ok(screen.includes('{PASSWORD_HINT}'), 'the add-employee form no longer renders PASSWORD_HINT')
  assert.ok(!screen.includes('12 حرفًا'), 'a hand-written 12-character hint is back in the screen')
  assert.ok(screen.includes('minLength={PASSWORD_MIN_LENGTH}'), 'the input no longer uses the shared minimum length')
  assert.ok(screen.includes('maxLength={PASSWORD_MAX_LENGTH}'), 'the input no longer uses the shared maximum length')
})
