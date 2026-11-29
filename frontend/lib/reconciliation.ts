/** Reconciliation status: only a shortage is "not matching". Equal or more cash counts as matching. Display only. */
export const reconciliation = (difference: number | null) => difference === null ? null : difference < 0 ? { ok: false, label: 'غير مطابق (عجز)' } : { ok: true, label: difference === 0 ? 'مطابق' : 'مطابق (زيادة)' }
