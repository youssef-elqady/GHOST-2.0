/** Product sections shown in the POS, the session add-product panel and the product forms.
 *  The stored category stays free text; old values are mapped to a section by name, nothing is rewritten. */
export type SectionId = 'fresh' | 'smoothie' | 'mojito' | 'shake' | 'cold' | 'hot' | 'ready' | 'sweets' | 'snacks' | 'extras' | 'other'

/** The ten POS tiles, in the order the owner chose (first = most used). The legacy names stay recognised, so nothing stored is rewritten. */
export const SECTIONS: { id: SectionId; label: string; categories: string[] }[] = [
  { id: 'fresh', label: 'فريش', categories: ['عصائر فريش'] },
  { id: 'smoothie', label: 'سموزي', categories: ['سموزي'] },
  { id: 'mojito', label: 'موهيتو', categories: ['موهيتو'] },
  { id: 'shake', label: 'ميلك شيك', categories: ['ميلك شيك'] },
  { id: 'cold', label: 'مشروبات باردة', categories: ['مشروبات باردة', 'مشروبات باردة تُعمل في المكان'] },
  { id: 'hot', label: 'مشروبات ساخنة', categories: ['شاي وقهوة', 'مشروبات ساخنة أخرى'] },
  { id: 'ready', label: 'مشروبات جاهزة', categories: ['مشروبات غازية', 'مياه', 'مشروبات الطاقة', 'عصائر معلبة'] },
  { id: 'sweets', label: 'حلويات', categories: ['حلويات وشوكولاتة'] },
  { id: 'snacks', label: 'سناكس', categories: ['سناكس أخرى', 'بسكويت', 'شيبسي'] },
  { id: 'extras', label: 'إضافات', categories: ['إضافات'] },
]
export const OTHER_SECTION = { id: 'other' as SectionId, label: 'أخرى' }
export const ALL_CATEGORIES = SECTIONS.flatMap((s) => s.categories).filter((c) => c !== 'مشروبات باردة تُعمل في المكان')

const norm = (s: string) => s.replace(/[\u064B-\u065F\u0640]/g, '').replace(/[أإآ]/g, 'ا').replace(/ة/g, 'ه').replace(/ى/g, 'ي').trim()

// Tested in order, on normalised text (no diacritics, ا for أ/إ, ه for ة, ي for ى).
const KEYWORDS: [RegExp, SectionId][] = [
  [/فريش|عصير طازج|طازج/, 'fresh'],
  [/سموزي|سموذي/, 'smoothie'],
  [/موهيتو/, 'mojito'],
  [/ميلك شيك/, 'shake'],
  [/ساخن|شاي|قهوه|نسكافيه|كابتشينو|لاتيه|ينسون|حلبه|قرفه|سحلب/, 'hot'],
  [/تعمل في المكان|ايس|مشروبات باردي?ه?/, 'cold'],
  [/اضافه|اضافات/, 'extras'],
  [/غازي|بيبسي|كولا|ميرندا|سفن|سبرايت|مياه|ماء|مشروب|طاقه|ريد بول|مونستر|عصير|تويست|ستينج/, 'ready'],
  [/حلو|شوكولا|كيك|معمول/, 'sweets'],
  [/بسكويت|شيبسي|شيبس|سناك|دوريتوس|تشيتوس|اندومي|فشار|مقرمش/, 'snacks'],
]

/** Section of a product: by its category if it is one of ours, otherwise by words in the category or name. */
export function sectionOf(category: string, name = ''): SectionId {
  const c = norm(category)
  // The old catch-all "made on site" category: tell smoothie / mojito / milkshake apart by the product name, else cold drinks.
  if (c === norm('مشروبات باردة تُعمل في المكان')) {
    for (const [re, id] of KEYWORDS) if ((id === 'smoothie' || id === 'mojito' || id === 'shake') && re.test(norm(name))) return id
    return 'cold'
  }
  for (const s of SECTIONS) if (s.categories.some((x) => norm(x) === c)) return s.id
  const text = `${norm(category)} ${norm(name)}`
  for (const [re, id] of KEYWORDS) if (re.test(text)) return id
  return 'other'
}
export const sectionLabel = (id: SectionId) => (id === 'other' ? OTHER_SECTION.label : SECTIONS.find((s) => s.id === id)!.label)

export type ProductGroup<T> = { id: SectionId; label: string; categories: { name: string; items: T[] }[] }

/** Products grouped by section, then by category, in a fixed order, each list sorted by name. */
export function groupProducts<T extends { name: string; category: string }>(products: T[], filter: 'all' | 'none' | SectionId = 'all'): ProductGroup<T>[] {
  const out: ProductGroup<T>[] = []
  if (filter === 'none') return out
  for (const s of [...SECTIONS, OTHER_SECTION]) {
    if (filter !== 'all' && filter !== s.id) continue
    const inSection = products.filter((p) => sectionOf(p.category, p.name) === s.id)
    if (inSection.length === 0) continue
    const names = [...new Set(inSection.map((p) => p.category.trim() || 'بدون فئة'))]
    const known = ('categories' in s ? s.categories : []) as string[]
    names.sort((a, b) => (known.indexOf(a) < 0 ? 99 : known.indexOf(a)) - (known.indexOf(b) < 0 ? 99 : known.indexOf(b)) || a.localeCompare(b, 'ar'))
    out.push({ id: s.id, label: s.label, categories: names.map((n) => ({ name: n, items: inSection.filter((p) => (p.category.trim() || 'بدون فئة') === n).sort((a, b) => a.name.localeCompare(b.name, 'ar')) })) })
  }
  return out
}
