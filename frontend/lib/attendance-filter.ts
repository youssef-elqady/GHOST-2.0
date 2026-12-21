/**
 * The staff filter the workers page links in with: /admin/attendance?staff=<userId>. The page reads it once on arrival
 * (components/admin-attendance.tsx:141, suppression 2 of 7, 21 Dec 2026), because the server render has no address bar to
 * read it from and a value read during render would differ between the two renders.
 *
 * Missing or empty means everyone, which is what the page shows with no filter at all.
 */
export function staffFilterFromSearch(search: string): string | null {
  return new URLSearchParams(search).get('staff') || null
}
