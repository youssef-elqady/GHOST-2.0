/** Outlined GHOST mark: line-art ghost, no fill, so it reads as a drawing on a receipt instead of a solid blob. */
export function GhostMarkOutline({ size = 20, strokeWidth = 1.7 }: { size?: number; strokeWidth?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 32 32" role="img" aria-label="GHOST" focusable="false" fill="none" stroke="currentColor" strokeWidth={strokeWidth} strokeLinecap="round" strokeLinejoin="round">
      <path d="M16 4.2c-5.1 0-8.5 3.6-8.5 8.7v11.4c0 1 .9 1.6 1.7 1l1.9-1.6c.5-.4 1.2-.4 1.7 0l1.6 1.4c.5.4 1.3.4 1.8 0l1.6-1.4c.5-.4 1.2-.4 1.7 0l1.9 1.6c.8.6 1.7 0 1.7-1V12.9c0-5.1-3.4-8.7-8.5-8.7Z" />
      <ellipse cx="12.7" cy="13.3" rx="1.4" ry="1.9" />
      <ellipse cx="19.3" cy="13.3" rx="1.4" ry="1.9" />
      <ellipse cx="16" cy="18.2" rx="1.1" ry="1.5" />
    </svg>
  )
}
