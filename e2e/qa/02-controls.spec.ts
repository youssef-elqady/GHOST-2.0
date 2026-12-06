import { expect, test, type Page } from '@playwright/test'
import { ADMIN_SCREENS, DESTRUCTIVE, LEAVES_PAGE, STAFF_SCREENS, type Screen } from './screens'
import { artifact, clickAndObserve, closeOverlays, goStaff, openAdmin, openStaff, ratchet, saveJson, watch, type Finding } from './support/qa'
import { pageReady, settle } from '../tests/support/helpers'

/**
 * The control audit: every enabled control on every screen is pressed once, and what happens is recorded.
 *
 * The rule the owner set (his message, 6 Dec 2026): "Do not classify a button as broken simply because clicking it does
 * not immediately change the current screen. Some controls open dialogs, require input, or perform background actions."
 * So a press counts as working when it opens a dialog, navigates, sends a request, changes the DOM, or raises a native
 * confirm box. Only a press with none of those is recorded as dead.
 *
 * Two kinds of control are not pressed and are reported as skipped instead: one whose label changes or destroys data
 * (closing a shift, a refund, a delete), and one that leaves the page (print, export). Their existence and their enabled
 * state are still inventoried; their effect is covered by the flow specs that own that decision.
 *
 * Findings go to qa-artifacts and through the ratchet in qa/baseline.json, not into a red build on the day it is written:
 * a dead control that already exists should be reported to the owner, not make every later run look broken.
 */

type Pressed = { screen: string; control: string; effect: string; detail: string }

const MAX_PER_SCREEN = 14

function candidates(page: Page): Promise<{ name: string }[]> {
  return page.evaluate(() => {
    const clean = (s: string | null) => (s ?? '').replace(/\s+/g, ' ').trim().slice(0, 70)
    const visible = (el: Element) => {
      const box = el.getBoundingClientRect()
      const style = getComputedStyle(el as HTMLElement)
      return box.width > 0 && box.height > 0 && style.visibility !== 'hidden' && style.display !== 'none'
    }
    return [...document.querySelectorAll('button')]
      .filter((b) => visible(b) && !(b as HTMLButtonElement).disabled)
      // The sidebar, the top bar and the shell's own tabs belong to every screen, not to this one. They are audited
      // once each in the shell test at the end of this file.
      .filter((b) => !b.closest('.admin-nav, .admin-sidebar, .admin-topbar, header.topbar, .nav-sidebar'))
      .map((b) => ({ name: clean(b.getAttribute('aria-label') || b.textContent) }))
      .filter((c) => c.name.length > 0)
  })
}

/** Opens the screen again after a press that navigated away. */
async function reopen(page: Page, screen: Screen): Promise<void> {
  if (screen.area === 'admin') {
    await page.goto(screen.route)
    await pageReady(page)
    return
  }
  await goStaff(page, screen.name)
  await settle(page)
}

async function auditScreen(page: Page, screen: Screen, findings: Finding[], pressed: Pressed[]): Promise<void> {
  await reopen(page, screen)
  const controls = await candidates(page)
  const seen = new Set<string>()
  let pressedHere = 0
  for (const control of controls) {
    const label = control.name
    if (seen.has(label)) continue
    seen.add(label)
    if (pressedHere >= MAX_PER_SCREEN) break
    if (DESTRUCTIVE.test(label)) {
      pressed.push({ screen: screen.id, control: label, effect: 'skipped', detail: 'destructive label: not pressed' })
      continue
    }
    if (LEAVES_PAGE.test(label)) {
      pressed.push({ screen: screen.id, control: label, effect: 'skipped', detail: 'leaves the page: not pressed' })
      continue
    }
    // Re-read by name on every press: a click can add or remove controls, so a stored index would point at a different
    // button than the one being audited.
    const target = page
      .locator('button:not([disabled])')
      .filter({ hasText: label })
      .or(page.locator(`button[aria-label="${label.replace(/"/g, '\\"')}"]`))
      .first()
    if ((await target.count()) === 0) continue
    if (!(await target.isVisible().catch(() => false))) continue
    const result = await clickAndObserve(page, target)
    pressedHere++
    pressed.push({
      screen: screen.id,
      control: label,
      effect: result.effect,
      detail: [result.requests.join(','), result.native, result.error].filter(Boolean).join(' '),
    })
    if (result.effect === 'none') {
      findings.push({
        kind: 'dead-control',
        screen: screen.id,
        target: label,
        detail: 'no dialog, navigation, request, DOM change or confirm box followed the press',
      })
    }
    if (result.error) findings.push({ kind: 'unclickable-control', screen: screen.id, target: label, detail: result.error })
    const stuck = await closeOverlays(page)
    if (stuck.length) findings.push({ kind: 'dialog-stuck', screen: screen.id, target: label, detail: stuck.join(' ') })
    await reopen(page, screen)
  }
}

test('admin: every enabled control is pressed once and its effect recorded', async ({ browser }) => {
  test.setTimeout(1_800_000)
  const { ctx, page } = await openAdmin(browser)
  await page.setViewportSize({ width: 1366, height: 768 })
  const problems = watch(page)
  const findings: Finding[] = []
  const pressed: Pressed[] = []
  try {
    for (const screen of ADMIN_SCREENS) {
      problems.length = 0
      await auditScreen(page, screen, findings, pressed)
      await page.screenshot({ path: artifact('controls', `admin-${screen.id.replace(/[^a-z0-9-]+/gi, '-')}.png`), fullPage: false })
      if (problems.length) findings.push({ kind: 'screen-error', screen: screen.id, target: 'page', detail: problems.join(' | ') })
    }
    saveJson('controls-admin.json', { pressed, findings })
    ratchet(findings)
  } finally {
    await ctx.close()
  }
})

test('staff: every enabled control is pressed once and its effect recorded', async ({ browser }) => {
  test.setTimeout(1_200_000)
  const { ctx, page } = await openStaff(browser)
  await page.setViewportSize({ width: 1366, height: 768 })
  const problems = watch(page)
  const findings: Finding[] = []
  const pressed: Pressed[] = []
  try {
    for (const screen of STAFF_SCREENS) {
      problems.length = 0
      await auditScreen(page, screen, findings, pressed)
      await page.screenshot({ path: artifact('controls', `staff-${screen.id.replace(/[^a-z0-9-]+/gi, '-')}.png`), fullPage: false })
      if (problems.length) findings.push({ kind: 'screen-error', screen: screen.id, target: 'page', detail: problems.join(' | ') })
    }
    saveJson('controls-staff.json', { pressed, findings })
    ratchet(findings)
  } finally {
    await ctx.close()
  }
})

/**
 * The shell's own controls, once each: the sidebar collapse, the theme switch, the mobile menu, the notification bell.
 * These are on every screen, so pressing them inside the per-screen walk would report the same finding thirty-five times.
 * The bell is expected to fail this audit: as written on 6 Dec 2026 it carries no handler, so pressing it does nothing.
 */
test('shell: the sidebar, theme, menu and notification controls all do something', async ({ browser }) => {
  const { ctx, page } = await openAdmin(browser)
  const findings: Finding[] = []
  const pressed: Pressed[] = []
  try {
    const shell = [
      { name: 'طي القائمة الجانبية', screen: 'admin:shell' },
      { name: 'توسيع القائمة الجانبية', screen: 'admin:shell' },
      { name: 'تفعيل الوضع الداكن', screen: 'admin:shell' },
      { name: 'تفعيل الوضع الفاتح', screen: 'admin:shell' },
      { name: 'فتح القائمة', screen: 'admin:shell' },
      { name: 'إغلاق القائمة', screen: 'admin:shell' },
      { name: 'تسجيل الخروج', screen: 'admin:shell' },
    ]
    for (const control of shell) {
      const target = page.locator(`button[aria-label="${control.name}"]`).first()
      if ((await target.count()) === 0) continue
      if (DESTRUCTIVE.test(control.name)) {
        pressed.push({ screen: control.screen, control: control.name, effect: 'skipped', detail: 'destructive label: not pressed' })
        continue
      }
      const result = await clickAndObserve(page, target)
      pressed.push({ screen: control.screen, control: control.name, effect: result.effect, detail: result.requests.join(',') })
      if (result.effect === 'none') {
        findings.push({ kind: 'dead-control', screen: control.screen, target: control.name, detail: 'the shell control did nothing' })
      }
      // The menu and the collapse change layout; put them back so the next control is where the name says it is.
      const back = page.locator(`button[aria-label="${control.name === 'طي القائمة الجانبية' ? 'توسيع القائمة الجانبية' : control.name === 'فتح القائمة' ? 'إغلاق القائمة' : control.name}"]`).first()
      if (control.name === 'تفعيل الوضع الداكن' && (await page.locator('button[aria-label="تفعيل الوضع الفاتح"]').count()) > 0) {
        await page.locator('button[aria-label="تفعيل الوضع الفاتح"]').first().click().catch(() => undefined)
      } else if ((await back.count()) > 0 && back !== target) {
        await back.click().catch(() => undefined)
      }
      await closeOverlays(page)
    }
    saveJson('controls-shell.json', { pressed, findings })
    ratchet(findings)
  } finally {
    await ctx.close()
  }
})

test('staff shell: the notification bell does something, or it is recorded as decoration', async ({ browser }) => {
  const { ctx, page } = await openStaff(browser)
  const findings: Finding[] = []
  try {
    const bell = page.locator('button[aria-label="التنبيهات"]').first()
    await expect(bell, 'the staff screen offers a notifications button').toBeVisible()
    const result = await clickAndObserve(page, bell)
    if (result.effect === 'none') {
      findings.push({
        kind: 'dead-control',
        screen: 'staff:shell',
        target: 'التنبيهات',
        detail: 'pressing the staff notification bell produced no dialog, navigation, request or change on screen',
      })
    }
    saveJson('controls-staff-bell.json', { effect: result.effect, findings })
    ratchet(findings)
  } finally {
    await ctx.close()
  }
})
