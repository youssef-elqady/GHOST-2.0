'use strict'

/**
 * GHOST desktop shell.
 *
 * Wraps the local GHOST frontend (Next.js on 127.0.0.1:3000) in its own Windows
 * window, so the venue PC opens GHOST like an application instead of a browser tab.
 *
 * Rules this file is built around (Youssef's Electron decision, 25 Nov 2026):
 *  - Two independent windows on the same PC: Staff and Admin, open at the same time.
 *  - Every window has its own cookie store, so one login never leaks into the other
 *    window (the browser version shares one `ghost_refresh` cookie across tabs).
 *  - Login does not survive a full close of the app: both cookie stores are in-memory
 *    (no `persist:` prefix on the partition), so nothing is written to disk.
 *  - The backend stays a Windows Service and the frontend keeps running on its own.
 *    This shell never starts, stops or restarts them; it only checks they are up and
 *    shows a clear waiting screen when they are not.
 *  - Nothing financial happens here. The shell loads the same pages the browser does.
 */

const { app, BrowserWindow, Menu, ipcMain, session, shell, dialog, nativeTheme, screen } = require('electron')

// The opening splash plays a short recitation before anyone has clicked; Chromium blocks that unless told otherwise.
app.commandLine.appendSwitch('autoplay-policy', 'no-user-gesture-required')
const path = require('node:path')
const fs = require('node:fs')
const http = require('node:http')
const https = require('node:https')

const pkg = require('./package.json')

const APP_VERSION = pkg.version
const APP_ID = 'com.ghost.venue'

// Keep the data folder name stable between a dev run and the packaged app, and set
// it before anything reads app.getPath('userData').
app.setName('GHOST')

const DEFAULT_CONFIG = {
  // localhost, not 127.0.0.1: the API allows exactly http://localhost:3000 as a frontend
  // origin (Authentication:RefreshToken:AllowedOrigins), and a different origin makes the
  // login and refresh calls fail CORS in the window.
  frontendUrl: 'http://localhost:3000',
  apiUrl: 'http://127.0.0.1:5153',
  healthPath: '/health/ready'
}

const ROLES = {
  staff: {
    key: 'staff',
    label: 'شاشة الموظف',
    description: 'الأجهزة، الجلسات، البيع، الشيفت',
    route: '/',
    partition: 'ghost-staff',
    icon: 'icon-staff.png',
    windowTitle: 'GHOST — شاشة الموظف',
    // The staff screen is the venue's own world: full screen, no frame, no taskbar,
    // no window controls. Leaving it takes the deliberate exit below.
    kiosk: true
  },
  admin: {
    key: 'admin',
    label: 'شاشة الإدارة',
    description: 'التقارير، الشيفتات، المخزون، الإعدادات',
    route: '/admin',
    partition: 'ghost-admin',
    icon: 'icon-admin.png',
    windowTitle: 'GHOST — شاشة الإدارة',
    // The admin screen is a normal, resizable window: the owner moves it between the
    // two screens and works in it with the keyboard (F11 for full screen).
    kiosk: false
  }
}

/** @type {Record<string, BrowserWindow|null>} */
// One instance can hold as many windows as the owner opens (owner, 3 Dec 23:56), grouped by role. Every window of a role
// shares that role's session store, so they are all on the same signed-in session.
const roleWindows = { staff: [], admin: [] }

function windowsOfRole(role) {
  return (roleWindows[role] || []).filter((win) => win && !win.isDestroyed())
}

function allWindows() {
  return Object.keys(ROLES).flatMap((key) => windowsOfRole(key))
}

/** Which role the person is looking at right now: the focused window, else the last one opened. */
function roleOfFocusedWindow() {
  const focused = BrowserWindow.getFocusedWindow()
  if (focused && !focused.isDestroyed()) return roleByContents.get(focused.webContents.id) || ''
  const last = allWindows().slice(-1)[0]
  return last ? roleByContents.get(last.webContents.id) || '' : ''
}
/** webContents id -> role, so IPC can tell which window asked. */
const roleByContents = new Map()
/** @type {BrowserWindow|null} */
let pickerWindow = null
let servicesTimer = null
let lastServices = null
let quitting = false

// ---------------------------------------------------------------- config ----

function readArgvValue(argv, name) {
  const prefix = `--${name}=`
  const hit = argv.find((arg) => arg.startsWith(prefix))
  return hit ? hit.slice(prefix.length) : null
}

function readJsonConfig() {
  const candidates = [
    path.join(path.dirname(app.getPath('exe')), 'desktop.config.json'),
    path.join(app.getPath('userData'), 'desktop.config.json')
  ]
  for (const file of candidates) {
    try {
      if (fs.existsSync(file)) {
        const parsed = JSON.parse(fs.readFileSync(file, 'utf8'))
        return { config: parsed, file }
      }
    } catch (error) {
      log(`desktop.config.json at ${file} could not be read: ${error.message}`)
    }
  }
  return { config: {}, file: null }
}

function normalizeUrl(value, fallback) {
  const raw = String(value || '').trim()
  if (!raw) return fallback
  const withScheme = /^https?:\/\//i.test(raw) ? raw : `http://${raw}`
  try {
    const url = new URL(withScheme)
    return `${url.protocol}//${url.host}`
  } catch {
    return fallback
  }
}

const jsonConfig = readJsonConfig().config || {}

const config = {
  frontendUrl: normalizeUrl(
    readArgvValue(process.argv, 'url') || process.env.GHOST_URL || jsonConfig.frontendUrl,
    DEFAULT_CONFIG.frontendUrl
  ),
  apiUrl: normalizeUrl(
    readArgvValue(process.argv, 'api') || process.env.GHOST_API_URL || jsonConfig.apiUrl,
    DEFAULT_CONFIG.apiUrl
  ),
  healthPath: jsonConfig.healthPath || DEFAULT_CONFIG.healthPath
}

/** Role baked into this build (a Staff-only or Admin-only exe), else null. */
function bakedRole() {
  const fromArgv = readArgvValue(process.argv, 'role') || process.env.GHOST_ROLE || pkg.ghostRole
  if (!fromArgv) return null
  const key = String(fromArgv).trim().toLowerCase()
  return ROLES[key] ? key : null
}

// --------------------------------------------------------------- logging ----

let logFile = null

function log(message) {
  const line = `${new Date().toISOString()} ${message}\n`
  try {
    if (!logFile) {
      const dir = path.join(app.getPath('userData'), 'logs')
      fs.mkdirSync(dir, { recursive: true })
      logFile = path.join(dir, 'desktop.log')
      if (fs.existsSync(logFile) && fs.statSync(logFile).size > 1_000_000) {
        fs.renameSync(logFile, `${logFile}.1`)
      }
    }
    fs.appendFileSync(logFile, line)
  } catch {
    // Logging must never take the app down.
  }
}

// -------------------------------------------------------------- services ----

function probe(url, timeoutMs = 2500) {
  return new Promise((resolve) => {
    const started = Date.now()
    let settled = false
    const finish = (result) => {
      if (settled) return
      settled = true
      resolve({ ...result, ms: Date.now() - started })
    }
    let request
    try {
      const client = url.startsWith('https:') ? https : http
      request = client.get(url, { timeout: timeoutMs, headers: { 'user-agent': `GHOST-Desktop/${APP_VERSION}` } }, (response) => {
        let body = ''
        response.setEncoding('utf8')
        response.on('data', (chunk) => {
          if (body.length < 4096) body += chunk
        })
        response.on('end', () => finish({
          ok: response.statusCode >= 200 && response.statusCode < 400,
          status: response.statusCode,
          body: body.slice(0, 400)
        }))
        response.on('error', (error) => finish({ ok: false, error: error.code || error.message }))
      })
      request.on('timeout', () => {
        request.destroy(new Error('timeout'))
      })
      request.on('error', (error) => finish({ ok: false, error: error.code || error.message }))
    } catch (error) {
      finish({ ok: false, error: error.code || error.message })
    }
  })
}

// The last health answer, so the waiting screen can say the database needs updating instead of waiting forever. The shell
// reads it here because a fetch from the file:// page is blocked by CORS (reviewer #2, 4 Dec 2026).
let lastHealth = { schemaBehind: false }

async function checkServices() {
  const [api, frontend] = await Promise.all([
    probe(config.apiUrl + config.healthPath, 2500),
    probe(config.frontendUrl, 2500)
  ])
  const apiReady = api.ok && /"?ready"?/i.test(api.body || '')
  let schemaBehind = false
  try { schemaBehind = JSON.parse(api.body || '{}').migrationsApplied === false } catch { schemaBehind = false }
  lastHealth = { schemaBehind }
  return {
    checkedAt: new Date().toISOString(),
    api: {
      ok: apiReady,
      detail: api.ok ? (apiReady ? 'ready' : 'starting') : (api.error || `HTTP ${api.status}`)
    },
    frontend: {
      ok: frontend.ok,
      detail: frontend.ok ? 'ready' : (frontend.error || `HTTP ${frontend.status}`)
    },
    config
  }
}

function broadcastServices(state) {
  lastServices = state
  if (pickerWindow && !pickerWindow.isDestroyed()) {
    pickerWindow.webContents.send('ghost:services', state)
  }
}

function startServiceWatch() {
  if (servicesTimer) return
  const tick = async () => {
    try {
      broadcastServices(await checkServices())
    } catch (error) {
      log(`service check failed: ${error.message}`)
    }
  }
  tick()
  servicesTimer = setInterval(tick, 4000)
}

function stopServiceWatch() {
  if (servicesTimer) {
    clearInterval(servicesTimer)
    servicesTimer = null
  }
}

// -------------------------------------------------------- window state ------

const stateFile = () => path.join(app.getPath('userData'), 'window-state.json')

function loadWindowState() {
  try {
    return JSON.parse(fs.readFileSync(stateFile(), 'utf8'))
  } catch {
    return {}
  }
}

let windowState = loadWindowState()

function saveWindowState(key, win) {
  if (!win || win.isDestroyed()) return
  if (win.isMinimized()) return
  const bounds = win.isMaximized() ? win.getNormalBounds() : win.getBounds()
  windowState = { ...windowState, [key]: { ...bounds, maximized: win.isMaximized() } }
  try {
    fs.writeFileSync(stateFile(), JSON.stringify(windowState, null, 2))
  } catch (error) {
    log(`window state not saved: ${error.message}`)
  }
}

/** Keep a window inside the screen: never wider or taller than the work area, never off the edge. */
function clampToWorkArea(bounds) {
  const area = screen.getPrimaryDisplay().workArea
  const width = Math.min(Math.max(bounds.width, 900), area.width)
  const height = Math.min(Math.max(bounds.height, 600), area.height)
  const x = Number.isFinite(bounds.x)
    ? Math.min(Math.max(bounds.x, area.x), area.x + area.width - width)
    : area.x + Math.round((area.width - width) / 2)
  const y = Number.isFinite(bounds.y)
    ? Math.min(Math.max(bounds.y, area.y), area.y + area.height - height)
    : area.y + Math.round((area.height - height) / 2)
  return { x, y, width, height }
}

function boundsOnScreen(key, fallback) {
  const saved = windowState[key]
  if (!saved || !Number.isFinite(saved.width) || !Number.isFinite(saved.height)) return clampToWorkArea(fallback)
  const visible = screen.getAllDisplays().some((display) => {
    const area = display.workArea
    const insideX = saved.x >= area.x - 40 && saved.x < area.x + area.width - 80
    const insideY = saved.y >= area.y - 40 && saved.y < area.y + area.height - 80
    return insideX && insideY
  })
  if (!visible) return clampToWorkArea(fallback)
  return clampToWorkArea({ x: saved.x, y: saved.y, width: Math.max(saved.width, 900), height: Math.max(saved.height, 600) })
}

// ---------------------------------------------------------- window setup ----

function hardenWebContents(contents) {
  contents.setWindowOpenHandler(({ url }) => {
    if (isInternalUrl(url)) {
      return { action: 'allow', overrideBrowserWindowOptions: { autoHideMenuBar: true } }
    }
    if (/^https?:/i.test(url)) shell.openExternal(url)
    return { action: 'deny' }
  })
  contents.on('will-navigate', (event, url) => {
    if (isInternalUrl(url)) return
    event.preventDefault()
    if (/^https?:/i.test(url)) shell.openExternal(url)
  })
  contents.on('will-attach-webview', (event) => event.preventDefault())
  contents.session.setPermissionRequestHandler((_wc, _permission, callback) => callback(false))
  contents.session.setPermissionCheckHandler(() => false)
}

function isInternalUrl(url) {
  try {
    const target = new URL(url)
    const frontend = new URL(config.frontendUrl)
    if (target.origin === frontend.origin) return true
    if (target.protocol === 'file:') return true
    return false
  } catch {
    return false
  }
}

function roleSession(role) {
  // No `persist:` prefix: the cookie store lives in memory only, so a full app
  // close really does end the login, and the two roles never share a cookie.
  return session.fromPartition(ROLES[role].partition)
}

function offlinePage(win, role) {
  win.loadFile(path.join(__dirname, 'renderer', 'offline.html'), {
    query: {
      role,
      target: config.frontendUrl + ROLES[role].route,
      api: config.apiUrl + config.healthPath,
      schema: lastHealth.schemaBehind ? 'behind' : 'ok'
    }
  })
}

async function loadRolePage(win, role) {
  const target = config.frontendUrl + ROLES[role].route
  const frontend = await probe(target, 2500)
  if (win.isDestroyed()) return
  if (frontend.ok) {
    win.loadURL(target)
  } else {
    log(`frontend not reachable (${frontend.error || frontend.status}); showing waiting screen for ${role}`)
    offlinePage(win, role)
  }
}

/** When the other role is already open, offset this window so both stay visible. */
function cascadeFromOtherRole(bounds) {
  const other = allWindows()[0]
  if (!other) return bounds
  const area = screen.getPrimaryDisplay().workArea
  const step = 34
  const right = area.x + area.width
  const bottom = area.y + area.height
  let { x, y, width, height } = { ...bounds, x: bounds.x + step, y: bounds.y + step }
  // A full-size window on a small screen leaves no room for the offset, so both
  // windows would land on top of each other. Give back exactly the room the
  // offset needs instead, and drop the offset when that would go too small.
  if (x + width > right) {
    if (right - x >= 1024) width = right - x
    else x = Math.max(area.x, right - width)
  }
  if (y + height > bottom) {
    if (bottom - y >= 680) height = bottom - y
    else y = Math.max(area.y, bottom - height)
  }
  return { ...bounds, x, y, width, height }
}

/**
 * The only way out of the staff screen: Ctrl+Shift+Q, or the window close Windows still
 * sends (Alt+F4). It asks in the shell's own window, centred over the screen it covers,
 * with إلغاء as the default answer; a confirmed exit goes back to the screen picker
 * instead of leaving the PC with nothing on it.
 */
let exitConfirmWindow = null

function requestStaffExit(win, attempt = 0) {
  if (!win || win.isDestroyed() || exitConfirmWindow) return
  if (win.isMinimized()) {
    // A modal question over a minimized owner may never show. Bring the screen back first
    // (the 'restore' handler puts the kiosk back), then ask.
    win.restore()
    win.show()
    win.focus()
    // Re-arming is capped (reviewer #2, 4 Dec 2026): a window that keeps reporting itself minimized must not keep the
    // question re-arming forever. After three tries the question is asked where it is.
    if (attempt < 3) setTimeout(() => requestStaffExit(win, attempt + 1), 400)
    else log('staff exit asked while the window still reported itself minimized')
    return
  }
  const width = 460
  const height = 236
  const parent = win.getBounds()
  exitConfirmWindow = new BrowserWindow({
    width,
    height,
    x: parent.x + Math.round((parent.width - width) / 2),
    y: parent.y + Math.round((parent.height - height) / 2),
    parent: win,
    modal: true,
    frame: false,
    resizable: false,
    movable: false,
    minimizable: false,
    maximizable: false,
    fullscreenable: false,
    skipTaskbar: true,
    alwaysOnTop: true,
    show: false,
    backgroundColor: '#12120f',
    title: 'GHOST',
    webPreferences: {
      preload: path.join(__dirname, 'renderer', 'confirm-preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
      spellcheck: false,
      devTools: false
    }
  })
  const confirm = exitConfirmWindow
  let showGuard = null
  const answerListener = (event, value) => {
    // Only this dialog's own page may answer.
    if (confirm.isDestroyed() || event.sender !== confirm.webContents) return
    settle(value)
  }
  const cleanup = () => {
    clearTimeout(showGuard)
    ipcMain.removeListener('ghost:staff-exit-answer', answerListener)
    if (exitConfirmWindow === confirm) exitConfirmWindow = null
  }
  const settle = (value) => {
    if (exitConfirmWindow !== confirm) return
    cleanup()
    if (!confirm.isDestroyed()) confirm.destroy()
    if (value !== 'exit' || win.isDestroyed()) {
      log('staff exit cancelled')
      if (!win.isDestroyed()) win.focus()
      return
    }
    win.__ghostExitAllowed = true
    const others = allWindows().filter((other) => other !== win)
    if (others.length === 0) createPickerWindow()
    log('staff exit confirmed')
    win.close()
  }
  ipcMain.on('ghost:staff-exit-answer', answerListener)
  // Any way the dialog disappears (answer, Alt+F4 on it, crash) clears the guard and the listener.
  confirm.on('closed', () => {
    cleanup()
    if (!win.isDestroyed() && !win.__ghostExitAllowed) win.focus()
  })
  confirm.once('ready-to-show', () => {
    confirm.show()
    confirm.focus()
  })
  // If the dialog never shows, do not leave the guard set: staff must be able to ask again.
  showGuard = setTimeout(() => {
    if (exitConfirmWindow === confirm && !confirm.isDestroyed() && !confirm.isVisible()) {
      log('staff exit dialog did not show, guard reset')
      confirm.destroy()
    }
  }, 4000)
  confirm.loadFile(path.join(__dirname, 'renderer', 'confirm.html'))
}

/**
 * The visible, deliberate way to put the staff screen down to the taskbar: a small tab in
 * the corner that has to be held for 1.5 seconds. A tap or a brush does nothing. It
 * minimizes only; the window, the staff session and the app stay alive, and the taskbar
 * button (or the staff shortcut) brings the screen back.
 */
const MINIMIZE_TAB_W = 40
const MINIMIZE_TAB_H = 26
const minimizeTabs = new Map()

function attachStaffMinimize(win) {
  if (!win || win.isDestroyed() || minimizeTabs.has(win)) return
  const b = win.getBounds()
  const tab = new BrowserWindow({
    width: MINIMIZE_TAB_W,
    height: MINIMIZE_TAB_H,
    x: b.x,
    y: b.y,
    parent: win,
    frame: false,
    resizable: false,
    movable: false,
    minimizable: false,
    maximizable: false,
    fullscreenable: false,
    skipTaskbar: true,
    show: false,
    focusable: false,
    backgroundColor: '#12120f',
    title: 'GHOST',
    webPreferences: {
      preload: path.join(__dirname, 'renderer', 'minimize-preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
      spellcheck: false,
      devTools: false
    }
  })
  tab.setOpacity(0.4)
  minimizeTabs.set(win, tab)
  tab.once('ready-to-show', () => {
    if (!tab.isDestroyed() && !win.isMinimized()) tab.showInactive()
  })
  tab.on('closed', () => minimizeTabs.delete(win))
  win.on('closed', () => {
    if (!tab.isDestroyed()) tab.destroy()
  })
  win.on('restore', () => {
    // Back from the taskbar: the screen is a kiosk again and the tab is back in its corner.
    if (win.isDestroyed()) return
    win.setMinimizable(false)
    win.setKiosk(true)
    log('staff window restored')
    if (!tab.isDestroyed()) tab.showInactive()
  })
  tab.loadFile(path.join(__dirname, 'renderer', 'minimize.html'))
}

function minimizeStaff(win) {
  if (!win || win.isDestroyed() || win.isMinimized()) return
  const tab = minimizeTabs.get(win)
  if (tab && !tab.isDestroyed()) tab.hide()
  // A kiosk window is not minimizable by the user; the shell allows it for this one call.
  // Leave kiosk first (a full-screen window ignores minimize on some systems), then
  // minimize; 'restore' below puts the kiosk back.
  win.setMinimizable(true)
  win.setKiosk(false)
  setTimeout(() => {
    if (win.isDestroyed()) return
    win.minimize()
    setTimeout(() => {
      if (win.isDestroyed()) return
      log(`staff window minimized (isMinimized=${win.isMinimized()})`)
      // If the window refused to minimize, the tab was hidden for nothing and the counter would look dead
      // (reviewer #2, 4 Dec 2026): bring the cover back so the staff screen is never left blank.
      if (!win.isMinimized()) {
        const cover = minimizeTabs.get(win)
        if (cover && !cover.isDestroyed()) cover.show()
      }
    }, 400)
  }, 250)
}

ipcMain.on('ghost:staff-minimize', (event) => {
  for (const [win, tab] of minimizeTabs) {
    if (!tab.isDestroyed() && tab.webContents === event.sender) minimizeStaff(win)
  }
})

function createRoleWindow(role) {
  const meta = ROLES[role]
  const fallback = { width: 1440, height: 900 }
  const kiosk = Boolean(meta.kiosk)
  const screenBounds = screen.getPrimaryDisplay().bounds
  const workArea = screen.getPrimaryDisplay().workArea
  const win = new BrowserWindow({
    ...(kiosk
      ? { x: screenBounds.x, y: screenBounds.y, width: screenBounds.width, height: screenBounds.height }
      : cascadeFromOtherRole(boundsOnScreen(role, fallback))),
    // The smallest window that still shows a whole admin screen at 100% scaling. It is
    // also capped by the work area: a minimum larger than the screen (1366x768 at 150%
    // scaling leaves 911x512) would open a window that cannot fit and clip the app.
    minWidth: kiosk ? undefined : Math.min(900, workArea.width),
    minHeight: kiosk ? undefined : Math.min(560, workArea.height),
    frame: !kiosk,
    kiosk,
    fullscreen: kiosk,
    fullscreenable: !kiosk,
    resizable: !kiosk,
    movable: !kiosk,
    minimizable: !kiosk,
    maximizable: !kiosk,
    show: false,
    backgroundColor: '#0e0e0d',
    title: meta.windowTitle,
    icon: path.join(__dirname, 'build', meta.icon),
    autoHideMenuBar: true,
    webPreferences: {
      partition: meta.partition,
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
      spellcheck: false,
      devTools: !app.isPackaged || process.argv.includes('--devtools')
    }
  })

  win.once('ready-to-show', () => {
    win.show()
    if (kiosk) {
      win.setKiosk(true)
      attachStaffMinimize(win)
    }
    else if (windowState[role] && windowState[role].maximized) win.maximize()
  })

  const contentsId = win.webContents.id
  roleByContents.set(contentsId, role)
  win.on('page-title-updated', (event) => event.preventDefault())
  // Coming back to a window re-reads what it shows: two windows on the same screen must not disagree (owner, 3 Dec 23:56).
  win.on('focus', () => {
    if (!win.isDestroyed()) win.webContents.send('ghost:window-focus')
  })
  if (!kiosk) {
    // A PC that loses power should still open where the owner left the admin window.
    let saveTimer = null
    const saveSoon = () => {
      clearTimeout(saveTimer)
      saveTimer = setTimeout(() => saveWindowState(role, win), 800)
    }
    win.on('resize', saveSoon)
    win.on('move', saveSoon)
    win.on('maximize', saveSoon)
    win.on('unmaximize', saveSoon)
    win.on('closed', () => clearTimeout(saveTimer))
  }
  // A Windows shutdown or logoff closes the window without the usual quit path. Standing in front of it would leave the
  // machine waiting on a question nobody is there to answer, so the OS always wins (reviewer #2, 4 Dec 2026).
  // Per window, not the global `quitting` (reviewer #2, 4 Dec 2026): one screen's session end must not silently allow
  // the other screen to close without its question.
  win.on('session-end', () => { win.__ghostSessionEnding = true })
  // Closing the staff screen is not a click away: it asks first, and the safe answer is
  // the default one. The admin window keeps the normal behaviour and remembers its place.
  win.on('close', (event) => {
    if (kiosk && !quitting && !win.__ghostExitAllowed && !win.__ghostSessionEnding) {
      event.preventDefault()
      requestStaffExit(win)
      return
    }
    if (!kiosk) saveWindowState(role, win)
  })
  win.on('closed', () => {
    // webContents is already gone here: only the id captured at creation is safe.
    roleByContents.delete(contentsId)
    roleWindows[role] = windowsOfRole(role).filter((w) => w !== win)
    log(`window closed: ${role} (${roleWindows[role].length} left)`)
  })

  win.webContents.on('did-fail-load', (_event, errorCode, errorDescription, validatedURL, isMainFrame) => {
    if (!isMainFrame || errorCode === -3) return
    log(`load failed for ${role}: ${errorCode} ${errorDescription} ${validatedURL}`)
    offlinePage(win, role)
  })

  win.webContents.on('render-process-gone', (_event, details) => {
    log(`renderer gone for ${role}: ${details.reason}`)
    if (quitting || win.isDestroyed()) return
    setTimeout(() => {
      if (!win.isDestroyed()) loadRolePage(win, role)
    }, 1200)
  })

  win.webContents.on('before-input-event', (event, input) => {
    if (input.type !== 'keyDown') return
    const pressed = String(input.key || '').toLowerCase()
    if (kiosk) {
      // The deliberate way out. Everything that would open another screen or drop the
      // full screen from the keyboard is swallowed here.
      if (input.control && input.shift && pressed === 'q') {
        event.preventDefault()
        requestStaffExit(win)
        return
      }
      if (input.alt || input.key === 'F11' || (input.control && (pressed === 'n' || pressed === 'w'))) {
        event.preventDefault()
        return
      }
    }
    if (input.key === 'F5' || (input.control && input.key.toLowerCase() === 'r')) {
      event.preventDefault()
      loadRolePage(win, role)
    } else if (input.key === 'F11') {
      event.preventDefault()
      win.setFullScreen(!win.isFullScreen())
    } else if (input.control && input.shift && input.key.toLowerCase() === 'i') {
      if (win.webContents.isDevToolsOpened()) win.webContents.closeDevTools()
      else win.webContents.openDevTools({ mode: 'detach' })
    }
  })

  roleSession(role)
  hardenWebContents(win.webContents)
  loadRolePage(win, role)
  return win
}

/**
 * Opening a role focuses the window it already has, unless a new one is asked for. `asNewWindow` opens another window of
 * the same role: same session, same login, independent view (owner, 3 Dec 23:56: analytics and invoices side by side).
 */
function openRole(role, { asNewWindow = false } = {}) {
  const key = String(role || '').toLowerCase()
  if (!ROLES[key]) return false
  const open = windowsOfRole(key)
  if (!asNewWindow && open.length > 0) {
    const existing = open[open.length - 1]
    if (existing.isMinimized()) existing.restore()
    existing.show()
    existing.focus()
    return true
  }
  const win = createRoleWindow(key)
  roleWindows[key].push(win)
  log(`window opened: ${key} (${roleWindows[key].length} open)`)
  return true
}

/** Ctrl+N and the menu: another window of the role the person is looking at, or the admin screen if none. */
function openNewWindow(focusedRole) {
  const role = ROLES[focusedRole] ? focusedRole : 'admin'
  return openRole(role, { asNewWindow: true })
}

function focusPicker() {
  if (pickerWindow && !pickerWindow.isDestroyed()) {
    if (pickerWindow.isMinimized()) pickerWindow.restore()
    pickerWindow.show()
    pickerWindow.focus()
    return
  }
  createPickerWindow()
}

function createPickerWindow() {
  pickerWindow = new BrowserWindow({
    width: 1000,
    height: 700,
    minWidth: 880,
    minHeight: 640,
    show: false,
    resizable: true,
    backgroundColor: '#0e0e0d',
    title: 'GHOST',
    icon: path.join(__dirname, 'build', 'icon.png'),
    autoHideMenuBar: true,
    webPreferences: {
      preload: path.join(__dirname, 'preload.js'),
      contextIsolation: true,
      nodeIntegration: false,
      sandbox: true,
      spellcheck: false,
      devTools: !app.isPackaged || process.argv.includes('--devtools')
    }
  })

  pickerWindow.once('ready-to-show', () => pickerWindow.show())
  pickerWindow.on('closed', () => {
    pickerWindow = null
  })

  pickerWindow.webContents.on('before-input-event', (event, input) => {
    if (input.type !== 'keyDown') return
    if (input.key === '1') openRole('staff')
    else if (input.key === '2') openRole('admin')
    else if (input.key === 'Escape') pickerWindow.close()
    else if (input.key === 'F11') {
      event.preventDefault()
      pickerWindow.setFullScreen(!pickerWindow.isFullScreen())
    }
  })

  hardenWebContents(pickerWindow.webContents)
  pickerWindow.loadFile(path.join(__dirname, 'renderer', 'picker.html'))
  if (lastServices) pickerWindow.webContents.once('did-finish-load', () => broadcastServices(lastServices))
}

// ---------------------------------------------------------------- menu ------

function buildMenu() {
  const roleItems = Object.values(ROLES).map((role) => ({
    label: role.label,
    click: () => openRole(role.key)
  }))
  return Menu.buildFromTemplate([
    {
      label: 'الشاشات',
      submenu: [
        { label: 'نافذة جديدة', accelerator: 'CmdOrCtrl+N', click: () => openNewWindow(roleOfFocusedWindow()) },
        { type: 'separator' },
        ...roleItems,
        { type: 'separator' },
        { label: 'اختيار الشاشة', click: () => focusPicker() },
        { type: 'separator' },
        { label: 'إغلاق النافذة', role: 'close' },
        { label: 'خروج من GHOST', click: () => app.quit() }
      ]
    },
    {
      label: 'عرض',
      submenu: [
        { label: 'إعادة تحميل', role: 'reload' },
        { label: 'تكبير', role: 'zoomIn' },
        { label: 'تصغير', role: 'zoomOut' },
        { label: 'حجم طبيعي', role: 'resetZoom' },
        { type: 'separator' },
        { label: 'ملء الشاشة', role: 'togglefullscreen' }
      ]
    },
    {
      label: 'مساعدة',
      submenu: [
        { label: `الإصدار ${APP_VERSION}`, enabled: false },
        {
          label: 'فتح مجلد السجلات',
          click: () => shell.openPath(path.join(app.getPath('userData'), 'logs'))
        },
        {
          label: 'معلومات التشغيل',
          click: () => dialog.showMessageBox({
            type: 'info',
            title: 'GHOST',
            message: `GHOST ${APP_VERSION}`,
            detail: `الشاشة: ${config.frontendUrl}\nخدمة GHOST: ${config.apiUrl}\nالنوافذ: ${Object.keys(ROLES).map((key) => `${key}:${windowsOfRole(key).length}`).join(' ') || 'مفيش'}`,
            buttons: ['تمام']
          })
        }
      ]
    }
  ])
}

// ------------------------------------------------------------- lifecycle ----

const requestedRole = bakedRole()
const gotLock = app.requestSingleInstanceLock({ role: requestedRole || '' })

if (!gotLock) {
  // A GHOST window is already running: the first instance takes over and focuses
  // the requested role window (or the picker) instead of opening a second copy.
  app.quit()
} else {
  app.setAppUserModelId(APP_ID)
  nativeTheme.themeSource = 'dark'

  app.on('second-instance', (_event, argv) => {
    const role = readArgvValue(argv, 'role')
    if (role && ROLES[role]) openRole(role)
    else focusPicker()
  })

  app.whenReady().then(() => {
    Menu.setApplicationMenu(buildMenu())
    log(`started v${APP_VERSION}; frontend=${config.frontendUrl} api=${config.apiUrl} role=${requestedRole || 'picker'}`)
    startServiceWatch()
    if (requestedRole) openRole(requestedRole)
    else createPickerWindow()
  })

  app.on('window-all-closed', () => {
    // Windows: closing every window ends the app. The services keep running.
    app.quit()
  })

  app.on('before-quit', () => {
    quitting = true
    stopServiceWatch()
    for (const key of Object.keys(ROLES)) {
      if (ROLES[key].kiosk) continue
      for (const win of windowsOfRole(key)) saveWindowState(key, win)
    }
  })

  app.on('will-quit', async () => {
    // Belt and braces: wipe both cookie stores so nothing survives the close.
    for (const role of Object.keys(ROLES)) {
      try {
        await session.fromPartition(ROLES[role].partition).clearStorageData()
      } catch (error) {
        log(`could not clear ${role} storage: ${error.message}`)
      }
    }
  })

  process.on('uncaughtException', (error) => {
    log(`uncaught: ${error.stack || error.message}`)
    if (app.isReady()) {
      dialog.showErrorBox('GHOST', `حصل خطأ في البرنامج واتسجل في اللوج.\n${error.message}`)
    }
  })
}

// ------------------------------------------------------------------ ipc -----

ipcMain.handle('ghost:state', async () => ({
  version: APP_VERSION,
  role: requestedRole,
  config,
  roles: Object.values(ROLES).map(({ key, label, description }) => ({ key, label, description })),
  services: lastServices || await checkServices(),
  windowRoles: Object.keys(ROLES).flatMap((key) => windowsOfRole(key).map(() => key)),
  windows: Object.keys(ROLES).map((key) => ({ role: key, count: windowsOfRole(key).length }))
}))

ipcMain.handle('ghost:open-role', (_event, role, options) => openRole(role, { asNewWindow: Boolean(options && options.newWindow) }))

// Opening another window from inside the app, for the role the click came from.
ipcMain.handle('ghost:new-window', (event) => {
  const role = roleByContents.get(event.sender.id) || 'admin'
  return openNewWindow(role)
})

ipcMain.handle('ghost:recheck', async () => {
  const state = await checkServices()
  broadcastServices(state)
  return state
})

ipcMain.handle('ghost:retry', async (event) => {
  const win = BrowserWindow.fromWebContents(event.sender)
  if (!win || win.isDestroyed()) return false
  const role = roleByContents.get(event.sender.id) || 'staff'
  await loadRolePage(win, role)
  return true
})

// The opening recitation plays in one window only. Staff and admin keep separate storage, so the claim lives here.
let openingAudioClaimedAt = 0
ipcMain.handle('ghost:claim-opening-audio', () => {
  const now = Date.now()
  if (now >= openingAudioClaimedAt && now - openingAudioClaimedAt < 20000) return false
  openingAudioClaimedAt = now
  return true
})
ipcMain.handle('ghost:quit', () => app.quit())
ipcMain.handle('ghost:close-window', (event) => {
  const win = BrowserWindow.fromWebContents(event.sender)
  if (win && !win.isDestroyed()) win.close()
})
ipcMain.handle('ghost:open-logs', () => shell.openPath(path.join(app.getPath('userData'), 'logs')))
