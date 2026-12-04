/** Builds an Excel-friendly CSV (UTF-8 with BOM so Arabic opens correctly). Cells starting with = + - @ are prefixed to stop formula injection. */
export function toCsv(headers: string[], rows: (string | number | null)[][]): string {
  // A plain number is data, not a formula: a negative money cell ("-1400.00") must stay a number so Excel sums it.
  // Only a string that starts like a formula AND is not a plain number gets the apostrophe.
  const plainNumber = /^-?\d+(\.\d+)?$/
  const cell = (v: string | number | null) => {
    let s = v === null ? '' : String(v)
    if (typeof v === 'string' && /^[=+\-@\t\r]/.test(s) && !plainNumber.test(s)) s = `'${s}`
    return /[",\n\r]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s
  }
  return '\uFEFF' + [headers, ...rows].map((r) => r.map(cell).join(',')).join('\r\n')
}

export function downloadCsv(name: string, csv: string) {
  const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }))
  const a = document.createElement('a')
  a.href = url; a.download = `${name}.csv`; a.click()
  URL.revokeObjectURL(url)
}
