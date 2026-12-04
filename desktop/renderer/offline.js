'use strict'

const bridge = window.ghostDesktop
const params = new URLSearchParams(window.location.search)
const role = params.get('role') === 'admin' ? 'admin' : 'staff'
const roleNames = { staff: 'شاشة الموظف', admin: 'شاشة الإدارة' }

document.getElementById('role-name').textContent = roleNames[role]
document.getElementById('detail-target').textContent = params.get('target') || '—'
document.getElementById('detail-api').textContent = params.get('api') || '—'

const retryButton = document.getElementById('retry')
const attemptLabel = document.getElementById('attempt')

// The window reloads this page on every failed attempt, so the counter lives in
// sessionStorage to keep counting instead of restarting at 1.
const ATTEMPT_KEY = 'ghost-offline-attempts'
const ATTEMPT_WINDOW_MS = 120000
let retrying = false

function loadAttempts() {
  try {
    const raw = JSON.parse(window.sessionStorage.getItem(ATTEMPT_KEY) || 'null')
    if (!raw || typeof raw.n !== 'number') return 0
    if (Date.now() - Number(raw.t || 0) > ATTEMPT_WINDOW_MS) return 0
    return raw.n
  } catch {
    return 0
  }
}

function saveAttempts() {
  try {
    window.sessionStorage.setItem(ATTEMPT_KEY, JSON.stringify({ n: attempts, t: Date.now() }))
  } catch {
    /* file origin without storage */
  }
}

let attempts = loadAttempts()

function paintAttempts()

// A database that needs an upgrade is not "still starting up" (reviewer #2, 4 Dec 2026): the API answers /health/ready with
// migrationsApplied:false, and no amount of waiting will fix it. Say so plainly instead of spinning forever.
async function checkSchema() {
  const api = (params.get('api') || '').replace(/\/health\/ready$/, '')
  if (!api) return
  try {
    const r = await fetch(`${api}/health/ready`, { cache: 'no-store' })
    const body = await r.json()
    if (body && body.migrationsApplied === false) {
      document.querySelector('.waiting-card h1').textContent = 'قاعدة البيانات محتاجة تحديث'
      document.querySelector('.waiting-card p').innerHTML =
        'النسخة الجديدة محتاجة تحديث لقاعدة البيانات، والشاشة مش هتفتح قبل كده.<br />افتح Check-GHOST.ps1 وابعت النتيجة للمسؤول، وما تعملش التحديث من غير موافقته المكتوبة.'
      attemptLabel.textContent = 'بانتظار تحديث قاعدة البيانات'
    }
  } catch { /* the service is down: the normal waiting message already covers that */ }
}

void checkSchema() {
  attemptLabel.textContent = attempts > 0
    ? `محاولة رقم ${attempts} — بيعيد لوحده كل 5 ثواني`
    : 'بيحاول تلقائيًا كل 5 ثواني'
}

paintAttempts()

async function retry() {
  if (retrying) return
  retrying = true
  attempts += 1
  saveAttempts()
  retryButton.disabled = true
  paintAttempts()
  try {
    await bridge.retry()
  } catch {
    attemptLabel.textContent = 'تعذر إعادة المحاولة'
  } finally {
    retryButton.disabled = false
    retrying = false
  }
}

retryButton.addEventListener('click', retry)
document.getElementById('close').addEventListener('click', () => bridge.closeWindow())

// Keep trying on its own, so the window opens the moment the services are up.
setInterval(() => {
  if (document.visibilityState === 'visible') retry()
}, 5000)

window.addEventListener('focus', () => {
  if (attempts === 0) retry()
})
