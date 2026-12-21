/**
 * The receipt ghost: a domed head with a wavy cloth hem, black outline, white body, solid black eyes and mouth.
 * Pure black and white so a thermal head prints it cleanly; no gray, no bitmap.
 *
 * `tone` picks the ground it sits on: `ink` is the mark drawn on white paper (black stroke, white body), `reverse` is
 * the same drawing knocked out of a solid black block (white stroke, the block itself showing through the body). The
 * cloth shading is dropped in reverse: a half-opacity white line on a thermal head prints as a dithered gray, and the
 * mark has to stay two-tone to stay clean at 203 dpi.
 */
export function GhostMarkReceipt({ size = 20, strokeWidth = 2.2, tone = 'ink' }: { size?: number; strokeWidth?: number; tone?: 'ink' | 'reverse' }) {
  const reverse = tone === 'reverse'
  const ink = reverse ? '#ffffff' : 'currentColor'
  return (
    <svg width={size} height={size} viewBox="0 0 100 100" role="img" aria-label="GHOST" focusable="false">
      <path
        d="M50 7c-15.5 0-25.5 10.5-25.5 25.5 0 9.5-3.2 16.5-7.4 22.8C12.5 62.6 8 68.6 8 74.4c0 6.6 5.6 9.8 12 7.6 4.7-1.6 7.8-.4 9.8 3.4 2.6 4.8 7.8 6.4 12.4 3.4 3-2 5.8-2 8.8 0 4.6 3 9.8 1.4 12.4-3.4 2-3.8 5.1-5 9.8-3.4 6.4 2.2 12-1 12-7.6 0-5.8-4.5-11.8-9.1-19.1-4.2-6.3-7.4-13.3-7.4-22.8C75.5 17.5 65.5 7 50 7Z"
        fill={reverse ? 'none' : '#ffffff'}
        stroke={ink}
        strokeWidth={strokeWidth}
        strokeLinejoin="round"
      />
      <ellipse cx="40.5" cy="34" rx="3.6" ry="5.4" fill={ink} />
      <ellipse cx="59.5" cy="34" rx="3.6" ry="5.4" fill={ink} />
      <ellipse cx="50" cy="47" rx="3.4" ry="5.6" fill={ink} />
      {!reverse && <path d="M34 62c-2.6 6-4.4 12-5 18M66 62c2.6 6 4.4 12 5 18M50 66v14" fill="none" stroke="currentColor" strokeWidth="1.1" strokeLinecap="round" opacity="0.55" />}
    </svg>
  )
}
