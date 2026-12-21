#!/usr/bin/env node
/**
 * Generates docs/qa/ui-inventory.json from the source tree.
 *
 * Two inputs:
 *   scripts/ui-screen-map.json  the attribution: which screen each component renders, its Arabic name, the roles that
 *                               may open it, and the detail routes that hang off it. Edited by hand when a screen is
 *                               added or its components change. Nothing in it is a measurement.
 *   the source tree             everything that is a measurement: routes, per-screen control counts, data-testid values,
 *                               the spec files and their test declarations.
 *
 * Counting rules, fixed here so the numbers mean the same thing every run:
 *   buttons   <button and <Button, summed per screen over the components that screen names (a component shared by two
 *             screens is counted once for each screen that renders it)
 *   inputs    <input, <select and <textarea, same rule
 *   links     <Link, same rule
 *   dialogs   role="dialog", same rule
 *   tables    <table, same rule
 *   testids   distinct data-testid values in the union of all mapped components (a component's ids count once)
 *   specs     e2e/tests/**\/*.spec.ts
 *   tests     test( declarations at the start of a line
 *
 * Usage: node scripts/gen-ui-inventory.mjs [--root .] [--out docs/qa/ui-inventory.json] [--check]
 *   --check writes nothing and exits 1 when the committed file differs from what the source produces.
 */
import { readFileSync, writeFileSync, readdirSync, statSync, existsSync } from 'node:fs'
import { join, relative } from 'node:path'
import { execSync } from 'node:child_process'
import { createHash } from 'node:crypto'

const args = process.argv.slice(2)
const argOf = (name, fallback) => {
  const i = args.indexOf(name)
  return i === -1 ? fallback : args[i + 1]
}
const ROOT = argOf('--root', '.')
const OUT = argOf('--out', 'docs/qa/ui-inventory.json')
const CHECK = args.includes('--check')

const read = (p) => readFileSync(join(ROOT, p), 'utf8')
const count = (text, re) => (text.match(re) ?? []).length
const walk = (dir, out = []) => {
  const abs = join(ROOT, dir)
  if (!existsSync(abs)) return out
  for (const name of readdirSync(abs)) {
    const rel = join(dir, name)
    if (statSync(join(ROOT, rel)).isDirectory()) walk(rel, out)
    else out.push(rel)
  }
  return out
}
const git = (cmd) => {
  try {
    return execSync(`git -C ${JSON.stringify(ROOT)} ${cmd}`, { encoding: 'utf8' }).trim()
  } catch {
    return ''
  }
}

const map = JSON.parse(read('scripts/ui-screen-map.json'))
const componentText = new Map()
for (const screen of map) for (const c of screen.components) {
  if (!componentText.has(c)) componentText.set(c, existsSync(join(ROOT, 'frontend', c)) ? read(join('frontend', c)) : '')
}

const BUTTON = /<button|<Button\b/g
const INPUT = /<input|<select|<textarea/g
const LINK = /<Link\b/g
const DIALOG = /role="dialog"/g
const TABLE = /<table/g
const TESTID = /data-testid="([^"]+)"/g

const testIdsOf = (components) => {
  const ids = new Set()
  for (const c of components) for (const m of (componentText.get(c) ?? '').matchAll(TESTID)) ids.add(m[1])
  return [...ids].sort()
}
const sumOver = (components, re) => components.reduce((n, c) => n + count(componentText.get(c) ?? '', re), 0)

// The spec side: what exists, what each file declares, which admin routes it names.
const specFiles = walk('e2e/tests').filter((f) => f.endsWith('.spec.ts')).sort()
const specs = specFiles.map((file) => {
  const text = read(file)
  const tests = [...text.matchAll(/^\s*test\((['"`])([\s\S]*?)\1/gm)].map((m) => m[2].replace(/\s+/g, ' ').trim())
  const adminRoutes = [...new Set([...text.matchAll(/['"`](\/admin[^'"`]*)['"`]/g)].map((m) => m[1]))].sort()
  return {
    file,
    tests,
    adminRoutes,
    closesShift: /closeShift|إغلاق الشيفت/.test(text),
    consistency: /consistency/i.test(text),
  }
})
const specText = new Map(specs.map((s) => [s.file, read(s.file)]))

const routes = walk('frontend/app').filter((f) => f.endsWith('page.tsx')).map((f) => {
  const route = '/' + relative('frontend/app', f).replace(/\/?page\.tsx$/, '')
  return route === '/' ? '/' : route.replace(/\/$/, '')
})

const screens = map.map((screen) => {
  const ids = testIdsOf(screen.components)
  // A spec covers a screen when it names its route, or, for a staff section that lives at "/", its Arabic name.
  const coveredBy = specs.filter((s) => {
    const text = specText.get(s.file) ?? ''
    if (screen.route !== '/') return text.includes(`'${screen.route}'`) || text.includes(`"${screen.route}"`) || text.includes('`' + screen.route)
    return text.includes(screen.nameAr)
  }).map((s) => s.file)
  return {
    id: screen.id,
    area: screen.area,
    route: screen.route,
    nameAr: screen.nameAr,
    requiredRoles: screen.requiredRoles,
    roleNote: screen.roleNote,
    detailRoutes: screen.detailRoutes,
    components: screen.components,
    controls: {
      buttons: sumOver(screen.components, BUTTON),
      inputs: sumOver(screen.components, INPUT),
      links: sumOver(screen.components, LINK),
      dialogs: sumOver(screen.components, DIALOG),
      tables: sumOver(screen.components, TABLE),
    },
    selectors: {
      dataTestIds: ids,
      count: ids.length,
      reliesOnLabelsOnly: ids.length === 0,
    },
    coveredBy,
    uncovered: coveredBy.length === 0,
  }
})

const allComponents = [...new Set(map.flatMap((s) => s.components))]
const allIds = testIdsOf(allComponents)
const sum = (pick) => screens.reduce((n, s) => n + pick(s), 0)

// Components that carry a test id but belong to no screen in the map: the map has fallen behind the product.
const unattributed = walk('frontend/components')
  .filter((f) => f.endsWith('.tsx') && !allComponents.includes(f.replace(/^frontend\//, '')))
  .filter((f) => /data-testid=/.test(read(f)))
  .sort()

// A control that is drawn but does nothing: a <button whose own attributes carry no onClick, no submit and no form
// action. The opening tag is read with a brace-aware scan so a ">" inside an expression does not cut it short.
const deadControls = []
for (const c of allComponents) {
  const text = componentText.get(c) ?? ''
  for (let i = text.indexOf('<button'); i !== -1; i = text.indexOf('<button', i + 1)) {
    let j = i + '<button'.length
    let depth = 0
    for (; j < text.length; j++) {
      const ch = text[j]
      if (ch === '{') depth++
      else if (ch === '}') depth--
      else if (ch === '>' && depth === 0) break
    }
    const attrs = text.slice(i + '<button'.length, j).replace(/\s+/g, ' ').trim()
    if (/onClick|type="submit"|formAction|onPointerDown|onMouseDown/.test(attrs)) continue
    const label = attrs.match(/aria-label="([^"]+)"/)
    if (!label) continue
    deadControls.push({ component: c, label: label[1], attrs: attrs.slice(0, 160) })
  }
}

const inventory = {
  generated: {
    date: new Date().toISOString().slice(0, 10),
    repo: 'youssef-elqady/GHOST-2.0',
    tool: 'scripts/gen-ui-inventory.mjs (static extraction of frontend/app, frontend/components and e2e/tests) + scripts/ui-screen-map.json',
    // No commit id here on purpose (owner, 21 Dec 2026). A file cannot name the commit that contains it: the id would be
    // the commit it was generated from, which is always one behind the commit it ships in, so it reads as stale the
    // moment it is committed. The hash below is the honest equivalent - it covers every number in this file except this
    // block, so anyone can recompute it and see whether the content was produced by this tool or edited by hand.
    contentHash: '',
    note: 'Every number below is produced by the script from the source tree. The screen map is the only hand-maintained input; it holds attribution and Arabic names, never a measurement. contentHash is the SHA-256 of this file without the generated block.',
  },
  summary: {
    routes: routes.length,
    screens: screens.length,
    adminScreens: screens.filter((s) => s.area === 'admin').length,
    staffScreens: screens.filter((s) => s.area === 'staff').length,
    buttons: sum((s) => s.controls.buttons),
    inputs: sum((s) => s.controls.inputs),
    links: sum((s) => s.controls.links),
    distinctTestIds: allIds.length,
    existingSpecFiles: specs.length,
    existingTests: specs.reduce((n, s) => n + s.tests.length, 0),
    existingTestNote: 'test( declarations at the start of a line across e2e/tests; parameterised tests count once here.',
  },
  routes,
  screens,
  existingSpecs: specs,
  findings: [
    {
      id: 'QA-01',
      kind: 'dead-control',
      severity: 'low',
      source: 'generated',
      detail: 'Buttons with an aria-label, no onClick, no submit and no formAction. Each one is drawn and does nothing.',
      controls: deadControls,
    },
    {
      id: 'QA-02',
      kind: 'selector-gap',
      severity: 'info',
      source: 'generated',
      detail: 'Screens with no data-testid at all: automation can only address them by Arabic label or ARIA role.',
      screens: screens.filter((s) => s.selectors.reliesOnLabelsOnly).map((s) => s.id),
    },
    {
      id: 'QA-03',
      kind: 'coverage-gap',
      severity: 'info',
      source: 'generated',
      detail: 'Screens no spec file names by route (or, for a staff section, by its Arabic name).',
      screens: screens.filter((s) => s.uncovered).map((s) => s.id),
    },
    {
      id: 'QA-04',
      kind: 'stale-map',
      severity: 'info',
      source: 'generated',
      detail: 'Routes in frontend/app that no screen in scripts/ui-screen-map.json covers, and screens whose route has no page.tsx. Both mean the map has fallen behind the product.',
      // Detail routes need a record id and the login page is not a screen, so neither is expected in the map.
      unmappedRoutes: routes.filter((r) => r !== '/' && !r.includes('[') && r !== '/admin/login' && !screens.some((s) => s.route === r)),
      screensWithoutPage: screens.filter((s) => s.route !== '/' && !routes.includes(s.route)).map((s) => s.id),
    },
  ],
}

// The body is everything the source decides. The generated block records only how and when the file was produced, so it
// is excluded from both the hash and the check: a date cannot be reproduced and a commit id would be wrong by design.
const body = (json) => JSON.stringify({ ...json, generated: undefined })
inventory.generated.contentHash = createHash('sha256').update(body(inventory)).digest('hex')
const text = JSON.stringify(inventory, null, 1) + '\n'
if (CHECK) {
  // Everything but the generated block must match the source exactly.
  const current = existsSync(join(ROOT, OUT)) ? JSON.parse(read(OUT)) : {}
  if (body(current) !== body(inventory)) {
    console.error(`${OUT} is not what the source produces. Run: node scripts/gen-ui-inventory.mjs`)
    process.exit(1)
  }
  console.log(`${OUT} matches the source.`)
} else {
  writeFileSync(join(ROOT, OUT), text)
  const s = inventory.summary
  console.log(`wrote ${OUT} (contentHash ${inventory.generated.contentHash.slice(0, 12)}): ${s.routes} routes, ${s.screens} screens (${s.adminScreens} admin, ${s.staffScreens} staff), ${s.buttons} buttons, ${s.inputs} inputs, ${s.links} links, ${s.distinctTestIds} test ids, ${s.existingSpecFiles} spec files, ${s.existingTests} tests`)
}
