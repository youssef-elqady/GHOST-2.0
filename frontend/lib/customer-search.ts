export type NamedCustomer = { name: string }

/**
 * Fold rule F1 (docs/v2). Must stay identical to NameNormalizer.Fold in the backend.
 * NFKC; drop tatweel, Arabic marks U+064B-065F, U+0670, zero-width and bidi marks; fold alef/yaa/taa marbuta variants;
 * Arabic-Indic digits to ASCII; ASCII-only lower case; fixed whitespace set collapsed to one space; trimmed.
 * Display names are untouched. An empty result means an invalid name.
 */
export function foldName(s: string) {
  return s
    .normalize('NFKC')
    .replace(/[\u0640\u0670\u064B-\u065F\u200B-\u200F\u061C\uFEFF]/g, '')
    .replace(/[\u0623\u0625\u0622\u0671]/g, '\u0627')
    .replace(/\u0649/g, '\u064A')
    .replace(/\u0629/g, '\u0647')
    .replace(/[\u0660-\u0669]/g, (c) => String(c.charCodeAt(0) - 0x660))
    .replace(/[\u06F0-\u06F9]/g, (c) => String(c.charCodeAt(0) - 0x6f0))
    .replace(/[A-Z]/g, (c) => c.toLowerCase())
    .replace(/[\t-\r \u0085\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000]+/g, ' ')
    .replace(/^ | $/g, '')
}
export function filterCustomers<T extends NamedCustomer>(list: T[], query: string): T[] {
  const q = foldName(query)
  return q === '' ? list : list.filter((c) => foldName(c.name).includes(q))
}
