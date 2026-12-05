import { test, expect } from '@playwright/test'
import path from 'node:path'
import { pathToFileURL } from 'node:url'

/*
 * The launcher showed the client two answers at once (Youssef, 5 Dec 2026): a green "خدمة GHOST جاهزة" chip beside a red
 * banner "خدمة GHOST مش جاهزة دلوقتي", with the screen chip red. The banner was tied to "everything is up" while its
 * words named the API service, so a frontend that had not opened yet read as the service being down.
 *
 * These tests load the real picker.html with a stub bridge. They pin three things: the banner and the chips describe the
 * same sample, the banner names the part that is actually down, and no address or error code reaches the plain view.
 */

const PICKER = pathToFileURL(path.join(__dirname, '..', 'renderer', 'picker.html')).href

type Service = { ok: boolean; detail: string }
type Services = { api: Service; frontend: Service; checkedAt?: string; config?: Record<string, string> }

const CONFIG = {
  apiUrl: 'http://localhost:5153',
  healthPath: '/health/ready',
  frontendUrl: 'http://localhost:3000',
}

const up: Service = { ok: true, detail: 'ready' }
const refused: Service = { ok: false, detail: 'ECONNREFUSED' }

async function open(page: import('@playwright/test').Page, services: Services) {
  await page.addInitScript((svc) => {
    const w = window as unknown as { __emitServices?: (s: unknown) => void; __nextServices?: unknown }
    w.ghostDesktop = {
      state: () => Promise.resolve({ version: '1.0.0', services: svc, windowRoles: [] }),
      onServices: (callback: (s: unknown) => void) => { w.__emitServices = callback },
      recheck: () => Promise.resolve(w.__nextServices || svc),
      openRole: () => Promise.resolve(),
    } as unknown as never
  }, services)
  await page.goto(PICKER)
  await expect(page.locator('#version')).toHaveText('1.0.0')
}

function plainText(page: import('@playwright/test').Page) {
  return page.locator('body').innerText()
}

test('the service up and the screen still opening does not say the service is down', async ({ page }) => {
  await open(page, { api: up, frontend: refused, config: CONFIG })
  await expect(page.locator('#chip-api b')).toHaveText('جاهزة')
  await expect(page.locator('#chip-front b')).toHaveText('مش شغالة')
  await expect(page.locator('#notice')).toBeVisible()
  await expect(page.locator('#notice-title')).toHaveText('شاشة النظام لسه بتفتح')

  const seen = await plainText(page)
  expect(seen).not.toContain('خدمة GHOST مش جاهزة')
  expect(seen).not.toContain('ECONNREFUSED')
  expect(seen).not.toContain('http://')
})

test('both down names both parts', async ({ page }) => {
  await open(page, { api: refused, frontend: refused, config: CONFIG })
  await expect(page.locator('#notice-title')).toHaveText('خدمة GHOST وشاشة النظام مش شغالين دلوقتي')
})

test('everything up hides the banner', async ({ page }) => {
  await open(page, { api: up, frontend: up, config: CONFIG })
  await expect(page.locator('#chip-api b')).toHaveText('جاهزة')
  await expect(page.locator('#chip-front b')).toHaveText('جاهزة')
  await expect(page.locator('#notice')).toBeHidden()
})

test('an older sample never repaints over a newer one', async ({ page }) => {
  await open(page, { api: up, frontend: up, checkedAt: '2026-12-05T03:39:10.000Z', config: CONFIG })
  await expect(page.locator('#notice')).toBeHidden()

  await page.evaluate(() => {
    const w = window as unknown as { __emitServices?: (s: unknown) => void }
    w.__emitServices?.({
      api: { ok: false, detail: 'ECONNREFUSED' },
      frontend: { ok: false, detail: 'ECONNREFUSED' },
      checkedAt: '2026-12-05T03:39:05.000Z',
      config: { apiUrl: 'http://localhost:5153', healthPath: '/health/ready', frontendUrl: 'http://localhost:3000' },
    })
  })

  await expect(page.locator('#chip-api b')).toHaveText('جاهزة')
  await expect(page.locator('#chip-front b')).toHaveText('جاهزة')
  await expect(page.locator('#notice')).toBeHidden()
})

test('the addresses and error codes stay collapsed behind تفاصيل', async ({ page }) => {
  await open(page, { api: refused, frontend: up, config: CONFIG })
  const details = page.locator('#details')
  await expect(details).toBeVisible()
  await expect(details).not.toHaveAttribute('open', '')
  expect(await plainText(page)).not.toContain('http://')

  await page.locator('#details summary').click()
  const opened = await details.innerText()
  expect(opened).toContain('http://localhost:5153/health/ready')
  expect(opened).toContain('http://localhost:3000')
  expect(opened).toContain('ECONNREFUSED')
})

test('recheck repaints both chips and the banner from the new answer', async ({ page }) => {
  await open(page, { api: refused, frontend: refused, config: CONFIG })
  await expect(page.locator('#notice')).toBeVisible()

  await page.evaluate(() => {
    const w = window as unknown as { __nextServices?: unknown }
    w.__nextServices = {
      api: { ok: true, detail: 'ready' },
      frontend: { ok: true, detail: 'ready' },
      checkedAt: '2026-12-05T03:40:00.000Z',
      config: { apiUrl: 'http://localhost:5153', healthPath: '/health/ready', frontendUrl: 'http://localhost:3000' },
    }
  })
  await page.locator('#recheck').click()

  await expect(page.locator('#chip-api b')).toHaveText('جاهزة')
  await expect(page.locator('#chip-front b')).toHaveText('جاهزة')
  await expect(page.locator('#notice')).toBeHidden()
})
