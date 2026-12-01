export type NamedCustomer = { name: string }

/** Folds spacing and Arabic letter variants so "أحمد" and "احمد" match while searching the list. Display names are untouched. */
export function foldName(s: string) {
  return s.trim().replace(/\s+/g, ' ').replace(/[أإآٱ]/g, 'ا').replace(/ى/g, 'ي').replace(/ة/g, 'ه').replace(/[\u064B-\u0652\u0640]/g, '').toLowerCase()
}
export function filterCustomers<T extends NamedCustomer>(list: T[], query: string): T[] {
  const q = foldName(query)
  return q === '' ? list : list.filter((c) => foldName(c.name).includes(q))
}
