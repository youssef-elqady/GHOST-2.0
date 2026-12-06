import { expect, type APIRequestContext, type Browser, type Locator, type Page } from '@playwright/test'
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { API, adminPage, pageReady, pw, staffPage } from '../../tests/support/helpers'

/** Every write in this suite carries the header the API's local-origin policy asks for. */
export const H = { 'X-GHOST-Request': '1' }

/** Where the run leaves its evidence. The workflow uploads this directory. */
export const OUT = process.env.QA_OUT ?? 'qa-artifacts'

export function artifact(...parts: string[]): string {
  const p = join(OUT, ...parts)
  mkdirSync(dirname(p), { recursive: true })
  return p
}

export function saveJson(name: string, data: unknown): string {
  const p = artifact(name)
  writeFileSync(p, JSON.stringify(data, null, 1))
  return p
}

/**
 * A finding is something a person should fix or a decision they should take. It carries the screen, the control and what
 * was observed, so the report needs no rerun to be understood.
 */
export type Finding = { kind: string; screen: string; target: string; detail: string }

const BASELINE = process.env.QA_BASELINE ?? 'qa/baseline.json'

/**
 * The ratchet. Known findings live in qa/baseline.json; a run fails only when it finds something that is not in it, so a
 * new dead button is red the day it appears and an old one does not keep the suite red. With no baseline committed the
 * first run only reports: a human reads the findings and records them with QA_UPDATE_BASELINE=1.
 */
export function ratchet(findings: Finding[]): void {
  if (process.env.QA_UPDATE_BASELINE === '1') {
    writeFileSync(BASELINE, JSON.stringify({ updated: new Date().toISOString(), findings }, null, 1))
    return
  }
  if (!existsSync(BASELINE)) return
  const recorded = (JSON.parse(readFileSync(BASELINE, 'utf8')).findings ?? []) as Finding[]
  if (recorded.length === 0) return
  const key = (f: Finding) => `${f.kind}|${f.screen}|${f.target}`
  const known = new Set(recorded.map(key))
  const fresh = findings.filter((f) => !known.has(key(f)))
  expect(fresh, `findings that are not in ${BASELINE}: fix them, or record them with QA_UPDATE_BASELINE=1`).toEqual([])
}

/** What makes a page run bad: a script error, a console error, or a 5xx from the app's own API. */
export function watch(page: Page, answers: string[] = []): string[] {
  const problems: string[] = []
  page.on('pageerror', (e) => problems.push(`script: ${e.message}`))
  page.on('console', (m) => {
    if (m.type() !== 'error') return
    const text = m.text()
    // A 404 from the API is an answer the app is built on: no open shift, no current business day, no row for that id.
    // The gating browser suite expects the same 404s. The inventory records them as answers; a broken screen is a 5xx
    // or a script error, and those still fail below.
    if (/Failed to load resource.*status of 404/.test(text)) {
      answers.push(`answer: ${text.slice(0, 160)}`)
      return
    }
    problems.push(`console: ${text.slice(0, 160)}`)
  })
  page.on('response', (r) => {
    if (r.status() < 500) return
    const url = new URL(r.url())
    if (url.pathname.startsWith('/api/')) problems.push(`${r.status()} ${url.pathname}`)
  })
  return problems
}

/** Access tokens for the two CI users, for the checks that read the API beside the screen. */
export async function tokens(request: APIRequestContext): Promise<{ admin: Record<string, string>; staff: Record<string, string> }> {
  const login = async (username: string) =>
    (await (await request.post(`${API}/api/auth/login`, { data: { username, password: pw }, headers: H })).json()).accessToken as string
  return {
    admin: { Authorization: `Bearer ${await login('e2e_admin')}`, ...H },
    staff: { Authorization: `Bearer ${await login('e2e_staff')}`, ...H },
  }
}

export const openAdmin = (browser: Browser) => adminPage(browser)
export const openStaff = (browser: Browser) => staffPage(browser)

/** The staff sidebar button for a section. */
export function staffSection(page: Page, label: string): Locator {
  return page.locator('.nav-item', { hasText: label }).first()
}

/** Walks to a staff section. Returns false when the sidebar has no such button (a renamed section, not a crash). */
export async function goStaff(page: Page, label: string): Promise<boolean> {
  const button = staffSection(page, label)
  if ((await button.count()) === 0) return false
  await button.click()
  await pageReady(page)
  return true
}

const DIALOG = '[role="dialog"]'

export const dialogCount = (page: Page) => page.locator(DIALOG).count()

/**
 * Closes whatever a press opened, the way the app allows: Escape first (the app's dialog behaviour handles it), then the
 * dialog's own close control. Returns the trouble it could not clear, which is itself a finding.
 */
export async function closeOverlays(page: Page): Promise<string[]> {
  for (let attempt = 0; attempt < 3; attempt++) {
    if ((await dialogCount(page)) === 0) return []
    await page.keyboard.press('Escape')
    await page.waitForTimeout(200)
    if ((await dialogCount(page)) === 0) continue
    const closer = page.locator(
      `${DIALOG} button[aria-label="إغلاق"], ${DIALOG} button[aria-label="رجوع"], ${DIALOG} button:has-text("إلغاء"), ${DIALOG} button:has-text("رجوع"), ${DIALOG} button:has-text("تم")`,
    )
    if ((await closer.count()) > 0) {
      await closer.first().click({ timeout: 3000 }).catch(() => undefined)
      await page.waitForTimeout(200)
    }
  }
  return (await dialogCount(page)) > 0 ? ['a dialog stayed open after Escape and its own close control'] : []
}

export type ClickEffect = {
  effect: 'native-confirm' | 'dialog' | 'navigation' | 'request' | 'mutation' | 'none'
  requests: string[]
  native: string
  error: string
}

/**
 * Presses one control and records what actually happened: a dialog, a navigation, a request, a DOM change, a native
 * confirm box, or nothing at all. "Nothing at all" is the finding this suite exists to catch; "nothing changed on screen"
 * is not the same thing, because a request or a mutation underneath is still an action.
 */
export async function clickAndObserve(page: Page, target: Locator): Promise<ClickEffect> {
  const requests: string[] = []
  let native = ''
  const onRequest = (r: import('@playwright/test').Request) => {
    if (r.url().includes('/api/')) requests.push(`${r.method()} ${new URL(r.url()).pathname}`)
  }
  const onDialog = async (d: import('@playwright/test').Dialog) => {
    native = `${d.type()}: ${d.message().slice(0, 120)}`
    await d.dismiss().catch(() => undefined)
  }
  page.on('request', onRequest)
  page.on('dialog', onDialog)
  const before = await page.evaluate(() => {
    const w = window as unknown as { __qaMutations?: number; __qaObserver?: MutationObserver }
    w.__qaMutations = 0
    w.__qaObserver?.disconnect()
    w.__qaObserver = new MutationObserver((records) => {
      w.__qaMutations = (w.__qaMutations ?? 0) + records.length
    })
    w.__qaObserver.observe(document.documentElement, { subtree: true, childList: true, attributes: true, characterData: true })
    return { url: location.href, dialogs: document.querySelectorAll('[role="dialog"]').length }
  })
  let error = ''
  await target.click({ timeout: 5000 }).catch((e: Error) => {
    error = String(e.message).slice(0, 200)
  })
  await page.waitForTimeout(700)
  const after = await page.evaluate(() => {
    const w = window as unknown as { __qaMutations?: number }
    return { url: location.href, dialogs: document.querySelectorAll('[role="dialog"]').length, mutations: w.__qaMutations ?? 0 }
  })
  page.off('request', onRequest)
  page.off('dialog', onDialog)
  let effect: ClickEffect['effect'] = 'none'
  if (native) effect = 'native-confirm'
  else if (after.dialogs > before.dialogs) effect = 'dialog'
  else if (after.url !== before.url) effect = 'navigation'
  else if (requests.length) effect = 'request'
  else if (after.mutations > 0) effect = 'mutation'
  return { effect, requests, native, error }
}

/** Clicks the control a person would use to open a row, and gives back to the list. Returns the opened path, if any. */
export async function visitAndReturn(page: Page, route: string, opener: Locator): Promise<string> {
  const start = page.url()
  await opener.click({ timeout: 5000 }).catch(() => undefined)
  await page.waitForTimeout(600)
  const opened = page.url()
  if (opened !== start) {
    await page.goto(route)
    await pageReady(page)
  }
  return opened === start ? '' : opened
}
