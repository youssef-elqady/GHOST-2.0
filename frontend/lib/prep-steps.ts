/** Splits a stored preparation text into the steps a cashier follows, one action per step. */
// A drink card is read at a glance behind a counter, so the text the owner wrote (or the guide's line) is shown as
// numbered steps: split on sentence ends and on the "+" separators used in the recipes, and keep short fragments with
// the step before them instead of making a one-word step.
const SEPARATORS = /(?:[.!؟]\s+|\s*\+\s*|،\s*)/g

export function prepSteps(text: string | null | undefined): string[] {
  const raw = (text ?? '').replace(/\r/g, '').trim()
  if (!raw) return []
  // The preparation guide's shape: a "المقادير" block and a numbered "الخطوات" block. The steps are what a cashier
  // follows; the quantities are already in the ingredients table above, so only the steps are returned.
  const stepsBlock = raw.split(/الخطوات\s*:/)
  if (stepsBlock.length > 1) {
    return stepsBlock[1].split(/\n+/).map((l) => l.replace(/^\s*[-•]?\s*([0-9٠-٩]+)\s*[).\-–]?\s*/, '').trim()).filter(Boolean)
  }
  // Already numbered by hand (١) / 1) / 1- / ١-): respect the author's steps.
  const numbered = raw.split(/\n+/).map((l) => l.trim()).filter(Boolean)
  const marked = numbered.filter((l) => /^([0-9٠-٩]+)\s*[).\-–]/.test(l))
  if (marked.length >= 2 && marked.length >= numbered.length - 1) {
    return numbered.map((l) => l.replace(/^([0-9٠-٩]+)\s*[).\-–]\s*/, '').trim()).filter(Boolean)
  }
  const parts = numbered.flatMap((line) => line.split(SEPARATORS)).map((s) => s.replace(/^[\s،,+]+|[\s،,+]+$/g, '').trim()).filter(Boolean)
  const steps: string[] = []
  for (const part of parts) {
    const last = steps[steps.length - 1]
    // A two-word fragment on its own ("يقلّب" / "٣ جم") reads better with the step it belongs to.
    if (last && part.length < 6) steps[steps.length - 1] = `${last} ${part}`.replace(/\s+/g, ' ').trim()
    else steps.push(part)
  }
  return steps
}

/**
 * The card the bar reads, in three parts: what goes in the cup, what goes on the tray, and the steps in order.
 * The stored text is written that way (owner, 3 Dec 2026), so it is parsed once here and laid out by the component
 * instead of being printed as one block.
 */
export type PrepCard = {
  /** Each ingredient with its quantity split off, so the amount can be read at a glance. */
  ingredients: { qty: string; name: string }[]
  /** The serving kit (cup, lid, straw, napkin), shown as one quiet line. */
  serving: string[]
  steps: string[]
}

const INGREDIENT = /^[-•]\s*(.+?)\s+(جم|مل|فتلة|قطعة|كيس|مكعب)\s+(.+)$/

export function prepCard(text: string | null | undefined): PrepCard {
  const raw = (text ?? '').replace(/\r/g, '').trim()
  if (!raw) return { ingredients: [], serving: [], steps: [] }

  const ingredients: { qty: string; name: string }[] = []
  const serving: string[] = []
  let steps: string[] = []

  const stepsPart = raw.split(/الخطوات\s*:/)
  const head = stepsPart[0] ?? ''
  if (stepsPart.length > 1) {
    steps = stepsPart[1]
      .split(/\n+/)
      .map((l) => l.replace(/^\s*([0-9٠-٩]+)\s*[).\-–]\s*/, '').trim())
      .filter(Boolean)
  }

  for (const line of head.split(/\n+/)) {
    const trimmed = line.trim()
    if (!trimmed) continue
    if (trimmed.startsWith('التقديم')) {
      serving.push(...trimmed.replace(/^التقديم\s*:\s*/, '').split(/[،,]/).map((s) => s.trim()).filter(Boolean))
      continue
    }
    const m = trimmed.match(INGREDIENT)
    if (m) ingredients.push({ qty: `${m[1]} ${m[2]}`, name: m[3].trim() })
    else if (/^[-•]/.test(trimmed)) ingredients.push({ qty: '', name: trimmed.replace(/^[-•]\s*/, '').trim() })
  }

  if (steps.length === 0) steps = prepSteps(raw)
  return { ingredients, serving, steps }
}
