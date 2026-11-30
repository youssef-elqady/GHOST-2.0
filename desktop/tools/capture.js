'use strict'

/**
 * Screenshot harness: boots the real desktop shell (main.js) and captures the
 * picker plus both role windows, so the UI can be checked without Windows.
 *
 *   xvfb-run -a npx electron --no-sandbox tools/capture.js
 *
 * Output: $CAPTURE_DIR (default /tmp/shots) as numbered PNGs.
 */

const fs = require('node:fs')
const path = require('node:path')
const { app, BrowserWindow } = require('electron')

require('../main.js')

const OUT = process.env.CAPTURE_DIR || '/tmp/shots'
const OFFLINE_ONLY = process.argv.includes('--capture-offline')

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms))

async function shoot(win, name) {
  if (!win || win.isDestroyed()) {
    console.log(`skip ${name}: window gone`)
    return
  }
  win.show()
  win.focus()
  win.webContents.invalidate()
  await sleep(700)
  const image = await win.webContents.capturePage()
  fs.mkdirSync(OUT, { recursive: true })
  fs.writeFileSync(path.join(OUT, `${name}.png`), image.toPNG())
  const { width, height } = image.getSize()
  console.log(`captured ${name} ${width}x${height}`)
}

function findWindow(titlePart) {
  return BrowserWindow.getAllWindows().find((win) => win.getTitle().includes(titlePart))
}

app.whenReady().then(async () => {
  await sleep(4500)

  if (OFFLINE_ONLY) {
    const staff = BrowserWindow.getAllWindows()[0]
    await shoot(staff, '05-waiting-screen')
    console.log('windows:', BrowserWindow.getAllWindows().map((win) => win.getTitle()).join(' | '))
    app.quit()
    return
  }

  const picker = findWindow('GHOST')
  await shoot(picker, '01-picker-ready')

  if (picker) await picker.webContents.executeJavaScript("window.ghostDesktop.openRole('staff')")
  await sleep(3500)
  await shoot(findWindow('شاشة الموظف'), '02-staff-window')

  if (picker && !picker.isDestroyed()) await picker.webContents.executeJavaScript("window.ghostDesktop.openRole('admin')")
  await sleep(3500)
  await shoot(findWindow('شاشة الإدارة'), '03-admin-window')

  if (picker && !picker.isDestroyed()) {
    await picker.webContents.executeJavaScript('window.dispatchEvent(new Event("focus"))')
    await sleep(600)
    const tags = await picker.webContents.executeJavaScript(
      "Array.from(document.querySelectorAll('.role-open-tag')).map(t => t.hidden)"
    )
    console.log('open tags hidden flags:', JSON.stringify(tags))
    await shoot(picker, '04-picker-both-open')
  }

  console.log('windows:', BrowserWindow.getAllWindows().map((win) => win.getTitle()).join(' | '))
  app.quit()
})
