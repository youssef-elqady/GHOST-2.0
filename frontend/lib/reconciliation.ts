/**
 * Reconciliation status: only a shortage is "not matching". Equal or more cash counts as matching.
 * This is a standing decision by the venue owner: a surplus is accepted as matching and needs no
 * explanation, only a shortage requires a reason. The backend enforces the same rule; this helper
 * is display-only and must not grow stricter than the server. Display only.
 */
export const reconciliation = (difference: number | null) => difference === null ? null : difference < 0 ? { ok: false, label: 'غير مطابق (عجز)' } : { ok: true, label: difference === 0 ? 'مطابق' : 'مطابق (زيادة)' }
