// CSS discipline gate. No browser, no dependencies.
//   node scripts/css-audit.mjs            print the numbers and the problems
//   node scripts/css-audit.mjs --check    exit 1 if any number is WORSE than css-budget.json (use in CI)
//   node scripts/css-audit.mjs --update   lower the budget to today's numbers (never raises it)
import { readFileSync, writeFileSync, existsSync, readdirSync, statSync } from 'node:fs'
import { join, extname } from 'node:path'

const root = new URL('..', import.meta.url).pathname
const budgetPath = join(root, 'css-budget.json')

function walk(dir, out = []) {
  for (const name of readdirSync(dir)) {
    if (['node_modules', '.next', 'tests', 'scripts'].includes(name)) continue
    const p = join(dir, name)
    statSync(p).isDirectory() ? walk(p, out) : out.push(p)
  }
  return out
}
const files = walk(root)
const tsx = files.filter((f) => ['.tsx', '.ts'].includes(extname(f)) && !f.endsWith('.d.ts'))
const globalCss = readFileSync(join(root, 'app/globals.css'), 'utf8')
  .replace(/\/\*[\s\S]*?\*\//g, '')
  .replace(/url\([^)]*\)/g, '')
  .replace(/"[^"]*"|'[^']*'/g, '""')

// ---- numbers ----
const distinct = (re, text = globalCss) => new Set([...text.matchAll(re)].map((m) => m[1].trim().replace(/\s+/g, ' '))).size
const defined = new Set([...globalCss.matchAll(/\.([a-zA-Z_][\w-]*)/g)].map((m) => m[1]))
const breakpoints = new Set([...globalCss.matchAll(/\((?:max|min)-width:\s*(\d+)px\)/g)].map((m) => m[1]))
const inlineStyles = tsx.reduce((n, f) => n + (readFileSync(f, 'utf8').match(/style=\{\{/g) ?? []).length, 0)

// ---- classes used in TSX (static strings, template literals, string literals inside className={...}) ----
function classTokens(src) {
  const tokens = []
  const add = (s) => s.split(/\s+/).forEach((t) => t && tokens.push(t))
  for (const m of src.matchAll(/className="([^"]*)"/g)) add(m[1])
  let i = 0
  while ((i = src.indexOf('className={', i)) !== -1) {
    let depth = 0, j = i + 10
    for (; j < src.length; j++) {
      if (src[j] === '{') depth++
      else if (src[j] === '}' && --depth === 0) break
    }
    const expr = src.slice(i + 11, j)
    // A quoted string that is an operand of ===, !==, == or != is a VALUE BEING COMPARED, not a class being
    // applied (className={value === 'all' ? 'is-active' : ''} applies 'is-active', not 'all'). Drop those
    // operands before reading class names, on both sides of the operator.
    const noCompare = expr
      .replace(/(?:===|!==|==|!=)\s*(['"])(?:(?!\1).)*\1/g, (m) => m.replace(/(['"])[\s\S]*\1$/, "''"))
      .replace(/(['"])(?:(?!\1).)*\1\s*(?:===|!==|==|!=)/g, (m) => m.replace(/^(['"])[\s\S]*\1/, "''"))
    for (const m of expr.matchAll(/`([^`]*)`/g)) add(m[1].replace(/\$\{[^}]*\}/g, ' '))
    for (const m of noCompare.matchAll(/(?<![`\w])'([^']*)'|"([^"]*)"/g)) add(m[1] ?? m[2])
    i = j
  }
  return tokens
}
const ALLOW = /^(antialiased|sr-only|lucide.*|recharts.*|ui-.*|dark|light)$/
const used = new Map()
for (const f of tsx) for (const t of classTokens(readFileSync(f, 'utf8'))) {
  if (!/^[a-z][a-z0-9_-]*$/i.test(t) || t.endsWith('-') || ALLOW.test(t)) continue
  if (!used.has(t)) used.set(t, new Set())
  used.get(t).add(f.replace(root, ''))
}
const undefinedClasses = [...used.keys()].filter((c) => !defined.has(c)).sort()

const metrics = {
  classes: defined.size,
  distinctPx: distinct(/(?<![\w.-])(\d+(?:\.\d+)?)px/g),
  distinctGap: distinct(/(?<![\w-])gap:\s*([^;}]+)/g),
  distinctPadding: distinct(/(?<![\w-])padding:\s*([^;}]+)/g),
  distinctRadius: distinct(/border-radius:\s*([^;}]+)/g),
  distinctFontSize: distinct(/font-size:\s*([^;}]+)/g),
  distinctBreakpoints: breakpoints.size,
  smallTextUses: [...globalCss.matchAll(/font-size:\s*(\d+(?:\.\d+)?)px/g)].filter((m) => Number(m[1]) < 12).length,
  important: (globalCss.match(/!important/g) ?? []).length,
  inlineStyles,
  undefinedClasses: undefinedClasses.length,
}

console.log('CSS metrics (lower is better)\n')
for (const [k, v] of Object.entries(metrics)) console.log(`  ${k.padEnd(22)} ${v}`)
if (undefinedClasses.length) {
  console.log('\nClasses used in code but defined nowhere in app/globals.css:')
  for (const c of undefinedClasses) console.log(`  ${c.padEnd(24)} ${[...used.get(c)].slice(0, 3).join(', ')}`)
}

// ---- budget ratchet ----
const arg = process.argv[2]
if (arg === '--update') {
  const old = existsSync(budgetPath) ? JSON.parse(readFileSync(budgetPath, 'utf8')) : {}
  const next = Object.fromEntries(Object.entries(metrics).map(([k, v]) => [k, k in old ? Math.min(old[k], v) : v]))
  writeFileSync(budgetPath, JSON.stringify(next, null, 2) + '\n')
  console.log('\ncss-budget.json written (it only ever goes down).')
} else if (arg === '--check') {
  if (!existsSync(budgetPath)) { console.error('\nNo css-budget.json: run with --update first.'); process.exit(1) }
  const budget = JSON.parse(readFileSync(budgetPath, 'utf8'))
  const worse = Object.entries(metrics).filter(([k, v]) => k in budget && v > budget[k])
  if (worse.length) {
    console.error('\nFAIL: CSS got messier than the budget:')
    for (const [k, v] of worse) console.error(`  ${k}: ${v} > budget ${budget[k]}`)
    process.exit(1)
  }
  const better = Object.entries(metrics).filter(([k, v]) => k in budget && v < budget[k])
  console.log(better.length ? `\nOK. Better than budget on ${better.length} metric(s): run --update to lock it in.` : '\nOK. Within budget.')
}
