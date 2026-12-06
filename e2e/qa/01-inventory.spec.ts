import { expect, test, type Page } from '@playwright/test'
import { ADMIN_SCREENS, STAFF_SCREENS, type Screen } from './screens'
import { artifact, goStaff, openAdmin, openStaff, saveJson, watch } from './support/qa'
import { pageReady, settle } from '../tests/support/helpers'

/**
 * The live inventory. One pass over every screen the product has, reading what is actually on it rather than what the
 * source says should be there: every visible control, its accessible name, its data-testid, whether it is enabled, every
 * input, every link target, every table, every dialog, the page's own overflow, text that is cut off, and a control that
 * something else is drawn on top of.
 *
 * The result is qa-artifacts/inventory-live.json plus a screenshot per screen. The source-side inventory in
 * docs/qa/ui-inventory.json is the map; this file is the territory, and the two are compared by a person, not by a guess.
 *
 * It also fails the run on the four things that mean a screen is broken rather than merely plain: a script error, a
 * console error, a 5xx from the app's own API, or the app's "could not load" screen.
 */

type Control = { name: string; testid: string; disabled: boolean }
type Field = { label: string; type: string; testid: string; required: boolean }
type Reading = {
  heading: string
  buttons: Control[]
  fields: Field[]
  links: string[]
  tables: number
  dialogs: number
  testids: string[]
  scrollWidth: number
  clientWidth: number
  clipped: string[]
  covered: string[]
  bodyLength: number
}

/** Reads the screen. Runs in the page, so it sees exactly what a person sees. */
async function read(page: Page): Promise<Reading> {
  return page.evaluate(() => {
    const text = (s: string | null | undefined) => (s ?? '').replace(/\s+/g, ' ').trim().slice(0, 80)
    const visible = (el: Element) => {
      const box = el.getBoundingClientRect()
      const style = getComputedStyle(el as HTMLElement)
      return box.width > 0 && box.height > 0 && style.visibility !== 'hidden' && style.display !== 'none'
    }
    const buttons = [...document.querySelectorAll('button')]
      .filter(visible)
      .map((b) => ({
        name: text(b.getAttribute('aria-label') || b.textContent),
        testid: b.getAttribute('data-testid') ?? '',
        disabled: (b as HTMLButtonElement).disabled,
      }))
    const fields = [...document.querySelectorAll('input, select, textarea')]
      .filter(visible)
      .map((el) => {
        const field = el as HTMLInputElement
        const id = field.getAttribute('id')
        const label = field.getAttribute('aria-label')
          || (id ? document.querySelector(`label[for="${id}"]`)?.textContent ?? '' : '')
          || field.closest('label')?.textContent
          || field.getAttribute('placeholder')
          || ''
        return {
          label: text(label),
          type: field.getAttribute('type') ?? el.tagName.toLowerCase(),
          testid: field.getAttribute('data-testid') ?? '',
          required: field.hasAttribute('required'),
        }
      })
    const links = [...document.querySelectorAll('a')].filter(visible).map((a) => a.getAttribute('href') ?? '')
    const testids = [...new Set([...document.querySelectorAll('[data-testid]')].map((el) => el.getAttribute('data-testid') ?? ''))]

    // Text that is cut off: only elements a person reads text in, and only when the box hides the rest without an ellipsis.
    const readers = 'td, th, dd, dt, h1, h2, h3, strong, b, label, button, a, p, span[data-testid]'
    const clipped = [...document.querySelectorAll(readers)]
      .filter((el) => {
        const style = getComputedStyle(el as HTMLElement)
        const hides = /hidden|clip/.test(`${style.overflowX} ${style.overflow}`)
        if (!hides || style.textOverflow === 'ellipsis') return false
        const box = el as HTMLElement
        return box.clientWidth > 0 && box.scrollWidth > box.clientWidth + 2 && (box.textContent ?? '').trim().length > 0
      })
      .slice(0, 5)
      .map((el) => text(el.textContent))

    // A control something else is drawn over: its own centre point belongs to another element.
    const covered: string[] = []
    const view = { w: document.documentElement.clientWidth, h: document.documentElement.clientHeight }
    for (const el of [...document.querySelectorAll('button, a, input, select')]) {
      if (!visible(el)) continue
      const box = el.getBoundingClientRect()
      const x = box.left + box.width / 2
      const y = box.top + box.height / 2
      if (x < 0 || y < 0 || x > view.w || y > view.h) continue
      const top = document.elementFromPoint(x, y)
      if (!top) continue
      if (top !== el && !el.contains(top) && !top.contains(el)) {
        covered.push(`${text(el.getAttribute('aria-label') || el.textContent) || el.tagName.toLowerCase()} under ${top.tagName.toLowerCase()}`)
      }
      if (covered.length >= 5) break
    }

    return {
      heading: text(document.querySelector('h1, h2')?.textContent),
      buttons,
      fields,
      links,
      tables: document.querySelectorAll('table, .ui-table').length,
      dialogs: document.querySelectorAll('[role="dialog"]').length,
      testids,
      scrollWidth: document.documentElement.scrollWidth,
      clientWidth: document.documentElement.clientWidth,
      clipped,
      covered,
      bodyLength: (document.body.innerText ?? '').length,
    }
  })
}

const slug = (s: Screen) => s.id.replace(/[^a-z0-9-]+/gi, '-')

async function capture(page: Page, screen: Screen, problems: string[], answers: string[] = []) {
  const reading = await read(page)
  await page.screenshot({ path: artifact('screens', `${slug(screen)}.png`), fullPage: true })
  return {
    id: screen.id,
    area: screen.area,
    route: screen.route,
    name: screen.name,
    ...reading,
    buttonCount: reading.buttons.length,
    fieldCount: reading.fields.length,
    disabledCount: reading.buttons.filter((b) => b.disabled).length,
    problems: [...problems],
    answers: [...answers],
  }
}

test('admin: every screen is inventoried from the running app, with no script error, console error or 5xx', async ({ browser }) => {
  test.setTimeout(900_000)
  const { ctx, page } = await openAdmin(browser)
  await page.setViewportSize({ width: 1366, height: 768 })
  const answers: string[] = []
  const problems = watch(page, answers)
  const records: unknown[] = []
  const broken: string[] = []
  try {
    for (const screen of ADMIN_SCREENS) {
      problems.length = 0
      answers.length = 0
      await page.goto(screen.route)
      await pageReady(page)
      const record = await capture(page, screen, problems, answers)
      records.push(record)
      const body = await page.locator('body').innerText()
      if (body.includes('تعذر تحميل')) broken.push(`${screen.id}: the app showed its could-not-load screen`)
      if (!record.heading) broken.push(`${screen.id}: no heading`)
      if (problems.length) broken.push(`${screen.id}: ${problems.join(' | ')}`)
    }
    saveJson('inventory-live-admin.json', records)
    expect(broken, 'admin screens that are broken rather than plain').toEqual([])
  } finally {
    await ctx.close()
  }
})

test('staff: every section is inventoried from the running app, with no script error, console error or 5xx', async ({ browser }) => {
  test.setTimeout(600_000)
  const { ctx, page } = await openStaff(browser)
  await page.setViewportSize({ width: 1366, height: 768 })
  const answers: string[] = []
  const problems = watch(page, answers)
  const records: unknown[] = []
  const broken: string[] = []
  try {
    for (const screen of STAFF_SCREENS) {
      problems.length = 0
      answers.length = 0
      if (!(await goStaff(page, screen.name))) {
        broken.push(`${screen.id}: the sidebar has no "${screen.name}" button`)
        continue
      }
      await settle(page)
      const record = await capture(page, screen, problems, answers)
      records.push(record)
      if (!record.heading) broken.push(`${screen.id}: no heading`)
      if (problems.length) broken.push(`${screen.id}: ${problems.join(' | ')}`)
    }
    saveJson('inventory-live-staff.json', records)
    expect(broken, 'staff sections that are broken rather than plain').toEqual([])
  } finally {
    await ctx.close()
  }
})

/**
 * The inventory's own consistency: every screen the sidebar offers is a screen this suite walks. A page added to the
 * product and not to qa/screens.ts would otherwise be silently outside every check here.
 */
test('the walked set matches the sidebar: no admin link and no staff button is left out', async ({ browser }) => {
  test.setTimeout(180_000)
  const { ctx, page } = await openAdmin(browser)
  try {
    const hrefs = await page.locator('.admin-nav a[href^="/admin"]').evaluateAll((links) =>
      links.map((a) => a.getAttribute('href') ?? ''),
    )
    const known = new Set(ADMIN_SCREENS.map((s) => s.route))
    const missing = [...new Set(hrefs)].filter((h) => !known.has(h))
    expect(missing, 'admin sidebar links that qa/screens.ts does not walk').toEqual([])
  } finally {
    await ctx.close()
  }
  const staff = await openStaff(browser)
  try {
    const labels = await staff.page.locator('.nav-item').evaluateAll((items) =>
      items.map((el) => (el.textContent ?? '').replace(/\s+/g, ' ').trim()),
    )
    const known = new Set(STAFF_SCREENS.map((s) => s.name))
    const missing = labels.filter((l) => !known.has(l))
    expect(missing, 'staff sidebar buttons that qa/screens.ts does not walk').toEqual([])
  } finally {
    await staff.ctx.close()
  }
})
