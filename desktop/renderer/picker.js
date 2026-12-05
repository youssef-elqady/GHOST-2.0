'use strict'

const bridge = window.ghostDesktop

const apiChip = document.getElementById('chip-api')
const frontChip = document.getElementById('chip-front')
const notice = document.getElementById('notice')
const noticeTitle = document.getElementById('notice-title')
const versionLabel = document.getElementById('version')
const recheckButton = document.getElementById('recheck')
const roleButtons = Array.from(document.querySelectorAll('.role'))
const detailApiUrl = document.getElementById('detail-api-url')
const detailFrontUrl = document.getElementById('detail-front-url')
const detailApiState = document.getElementById('detail-api-state')
const detailFrontState = document.getElementById('detail-front-state')

const openRoles = new Set()

function setChip(chip, state, detail) {
  chip.dataset.state = state
  const label = chip.querySelector('b')
  if (label) label.textContent = detail
}

function describe(kind, service) {
  if (!service) return 'بيتم الفحص…'
  if (service.ok) return 'جاهزة'
  if (kind === 'api' && service.detail === 'starting') return 'بتقوم'
  if (service.detail === 'ECONNREFUSED') return 'مش شغالة'
  if (service.detail === 'timeout') return 'مش بترد'
  return 'مش شغالة'
}

function paintDetails(services) {
  const config = services.config || {}
  if (config.apiUrl) detailApiUrl.textContent = `${config.apiUrl}${config.healthPath || ''}`
  if (config.frontendUrl) detailFrontUrl.textContent = config.frontendUrl
  detailApiState.textContent = services.api.ok ? 'جاهزة' : String(services.api.detail || '—')
  detailFrontState.textContent = services.frontend.ok ? 'جاهزة' : String(services.frontend.detail || '—')
}

// Two samples can be in flight at once (the 4-second watch and a manual recheck). The chips and the banner must describe
// the same moment, so an answer that is older than what is already on screen is dropped instead of repainting half the
// screen with it. That is how the client saw a green "خدمة GHOST جاهزة" beside a red banner (5 Dec 2026).
let lastCheckedAt = 0

function isStale(services) {
  const at = Date.parse(services.checkedAt || '')
  if (Number.isNaN(at)) return false
  if (at < lastCheckedAt) return true
  lastCheckedAt = at
  return false
}

// The banner says which part is down, in the client's words. "خدمة GHOST مش جاهزة دلوقتي" over a green GHOST chip was a
// lie about the service: the API was ready and only the screen had not opened yet (reviewer #2, 5 Dec 2026).
function renderServices(services) {
  if (!services || !services.api || !services.frontend) return
  if (isStale(services)) return
  const apiOk = Boolean(services.api.ok)
  const frontOk = Boolean(services.frontend.ok)

  setChip(apiChip, apiOk ? 'ok' : 'down', describe('api', services.api))
  setChip(frontChip, frontOk ? 'ok' : 'down', describe('frontend', services.frontend))

  notice.hidden = apiOk && frontOk
  if (!apiOk && !frontOk) noticeTitle.textContent = 'خدمة GHOST وشاشة النظام مش شغالين دلوقتي'
  else if (!apiOk) noticeTitle.textContent = 'خدمة GHOST مش جاهزة دلوقتي'
  else noticeTitle.textContent = 'شاشة النظام لسه بتفتح'

  paintDetails(services)
}

function paintOpenRoles() {
  for (const button of roleButtons) {
    const tag = button.querySelector('.role-open-tag')
    if (tag) tag.hidden = !openRoles.has(button.dataset.role)
  }
}

async function refreshOpenRoles() {
  try {
    const state = await bridge.state()
    openRoles.clear()
    for (const role of state.windowRoles || []) openRoles.add(role)
    paintOpenRoles()
  } catch {
    /* the picker stays usable without the tag refresh */
  }
}

for (const button of roleButtons) {
  button.addEventListener('click', async () => {
    const role = button.dataset.role
    button.disabled = true
    openRoles.add(role)
    paintOpenRoles()
    try {
      await bridge.openRole(role)
      await refreshOpenRoles()
    } finally {
      button.disabled = false
    }
  })
}

recheckButton.addEventListener('click', async () => {
  recheckButton.disabled = true
  setChip(apiChip, 'checking', 'بيتم الفحص…')
  setChip(frontChip, 'checking', 'بيتم الفحص…')
  try {
    renderServices(await bridge.recheck())
  } finally {
    recheckButton.disabled = false
  }
})

bridge.onServices((state) => {
  renderServices(state)
  refreshOpenRoles()
})

window.addEventListener('focus', refreshOpenRoles)

bridge.state().then((state) => {
  versionLabel.textContent = state.version
  renderServices(state.services)
  openRoles.clear()
  for (const role of state.windowRoles || []) openRoles.add(role)
  paintOpenRoles()
}).catch(() => {
  setChip(apiChip, 'down', 'تعذر الفحص')
  setChip(frontChip, 'down', 'تعذر الفحص')
  notice.hidden = false
  noticeTitle.textContent = 'خدمة GHOST وشاشة النظام مش شغالين دلوقتي'
})
