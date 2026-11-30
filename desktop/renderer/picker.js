'use strict'

const bridge = window.ghostDesktop

const apiChip = document.getElementById('chip-api')
const frontChip = document.getElementById('chip-front')
const notice = document.getElementById('notice')
const versionLabel = document.getElementById('version')
const recheckButton = document.getElementById('recheck')
const roleButtons = Array.from(document.querySelectorAll('.role'))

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

function renderServices(services) {
  if (!services) return
  setChip(apiChip, services.api.ok ? 'ok' : 'down', describe('api', services.api))
  setChip(frontChip, services.frontend.ok ? 'ok' : 'down', describe('frontend', services.frontend))
  notice.hidden = Boolean(services.api.ok && services.frontend.ok)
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
})
