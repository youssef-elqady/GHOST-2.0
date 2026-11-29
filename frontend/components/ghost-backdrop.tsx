/** Decorative background: slow glow and faint original button-style shapes. CSS only, no interaction, hidden from assistive tech. */
export function GhostBackdrop() {
  const shapes = [
    { k: 'tri', d: <path d="M12 3 22 20H2Z" /> },
    { k: 'cir', d: <circle cx="12" cy="12" r="9" /> },
    { k: 'crs', d: <path d="M4 4 20 20M20 4 4 20" /> },
    { k: 'sqr', d: <rect x="4" y="4" width="16" height="16" rx="1.5" /> },
  ]
  return (
    <div className="ghost-backdrop" aria-hidden="true" data-testid="ghost-backdrop">
      <span className="ghost-glow ghost-glow--a" />
      <span className="ghost-glow ghost-glow--b" />
      {shapes.map((s, i) => (
        <svg key={s.k} className={`ghost-shape ghost-shape--${i + 1}`} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round">{s.d}</svg>
      ))}
    </div>
  )
}
