/** Decorative background: slow soft glow only. CSS only, no interaction, hidden from assistive tech.
 *  The outlined button-style shapes were removed (4 Dec 2026): an empty outlined rectangle floating in blank page
 *  space reads as a control that failed to load. */
export function GhostBackdrop() {
  return (
    <div className="ghost-backdrop" aria-hidden="true" data-testid="ghost-backdrop">
      <span className="ghost-glow ghost-glow--a" />
      <span className="ghost-glow ghost-glow--b" />
    </div>
  )
}
