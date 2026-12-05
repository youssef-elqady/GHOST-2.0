'use strict'

const bridge = window.ghostDesktop
const params = new URLSearchParams(window.location.search)
const role = params.get('role') === 'admin' ? 'admin' : 'staff'
const roleNames = { staff: 'شاشة الموظف', admin: 'شاشة الإدارة' }

document.getElementById('role-name').textContent = roleNames[role]

const retryButton = document.getElementById('retry')
const hintLabel = document.getElementById('hint')
const details = document.getElementById('details')
const attemptsLabel = document.getElementById('detail-attempts')
const lastLabel = document.getElementById('detail-last')

// Addresses and attempt counts are for the admin. The cashier sees the plain message above and nothing else
// (reviewer #2, 5 Dec 2026): a client reading "http://localhost:3000/admin" learns nothing and worries.
document.getElementById('detail-target').textContent = params.get('target') || '—'
document.getElementById('detail-api').textContent = params.get('api') || '—'
if (role === 'admin') details.hidden = false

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

function paintAttempts() {
  attemptsLabel.textContent = String(attempts)
}

paintAttempts()

// A database that needs an upgrade is not "still starting up" (reviewer #2, 4 Dec 2026): /health/ready answers 503 with
// migrationsApplied:false, and no amount of waiting will fix it. The shell reads that answer (a fetch from this file:// page
// is blocked by CORS) and passes it here as ?schema=behind.
function checkSchema() {
  if (params.get('schema') !== 'behind') return
  const heading = document.querySelector('.waiting-card h1')
  const line = document.querySelector('.waiting-card p')
  if (heading) heading.textContent = 'قاعدة البيانات محتاجة تحديث'
  if (line) line.innerHTML = 'النسخة الجديدة محتاجة تحديث لقاعدة البيانات، والشاشة مش هتفتح قبل كده.<br />افتح Check-GHOST.ps1 وابعت النتيجة للمسؤول، وما تعملش التحديث من غير موافقته المكتوبة.'
  hintLabel.textContent = 'بانتظار تحديث قاعدة البيانات'
}

checkSchema()

function stamp() {
  const now = new Date()
  return [now.getHours(), now.getMinutes(), now.getSeconds()].map((n) => String(n).padStart(2, '0')).join(':')
}

async function retry() {
  if (retrying) return
  retrying = true
  attempts += 1
  saveAttempts()
  retryButton.disabled = true
  paintAttempts()
  lastLabel.textContent = stamp()
  try {
    await bridge.retry()
  } catch {
    lastLabel.textContent = `${stamp()} — تعذر`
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
