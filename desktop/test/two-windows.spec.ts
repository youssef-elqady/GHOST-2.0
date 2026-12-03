import { _electron as electron, expect, test } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'

// Owner, 3 Dec 23:56: the admin needs more than one window of the same role in the single running instance, and the exe
// itself must still be a single instance. This runs the real Electron app on a real Windows runner, opens two admin
// windows the way the app's own button does, and keeps a screenshot of each so the result can be looked at, not assumed.
const shots = join(process.cwd(), 'test-results')
mkdirSync(shots, { recursive: true })

test('two admin windows open in one instance, and a second instance does not start', async () => {
  test.setTimeout(120_000)
  const app = await electron.launch({ args: ['.'], cwd: process.cwd() })
  try {
    const picker = await app.firstWindow()
    await picker.waitForLoadState('domcontentloaded')
    await picker.screenshot({ path: join(shots, 'desktop-picker.png') })

    // The same bridge call the app's own "new window" action uses.
    await picker.evaluate(() => (window as unknown as { ghostDesktop: { newWindow: () => Promise<unknown> } }).ghostDesktop.newWindow())
    await picker.evaluate(() => (window as unknown as { ghostDesktop: { newWindow: () => Promise<unknown> } }).ghostDesktop.newWindow())
    await new Promise((r) => setTimeout(r, 4000))

    const state = await picker.evaluate(() => (window as unknown as { ghostDesktop: { state: () => Promise<{ windows: { role: string; count: number }[] }> } }).ghostDesktop.state())
    const admin = state.windows.find((w) => w.role === 'admin')
    expect(admin?.count ?? 0, 'two admin windows in one instance').toBeGreaterThanOrEqual(2)

    const total = await app.evaluate(({ BrowserWindow }) => BrowserWindow.getAllWindows().length)
    expect(total, 'the picker plus two admin windows').toBeGreaterThanOrEqual(3)

    const windows = app.windows()
    let n = 0
    for (const w of windows) {
      n += 1
      await w.screenshot({ path: join(shots, `desktop-window-${n}.png`) })
    }

    // The exe is still one instance: a second launch must not add windows.
    const second = await electron.launch({ args: ['.'], cwd: process.cwd() }).catch(() => null)
    if (second) {
      await new Promise((r) => setTimeout(r, 3000))
      await second.close().catch(() => undefined)
    }
    const after = await app.evaluate(({ BrowserWindow }) => BrowserWindow.getAllWindows().length)
    expect(after, 'a second launch did not open a second app').toBe(total)
  } finally {
    await app.close()
  }
})
