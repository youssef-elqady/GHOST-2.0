/** GHOST mark: an original ghost silhouette. Body follows currentColor; the eyes are cut out so it works on any background. */
export function GhostMark({ size = 20 }: { size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 32 32" role="img" aria-label="GHOST" focusable="false">
      <path fill="currentColor" fillRule="evenodd" d="M16 3.5c-5.5 0-9.5 4.1-9.5 9.7v12.2c0 1.1 1.2 1.7 2.1.9l2.1-1.9c.6-.5 1.4-.5 2 0l1.9 1.7c.6.5 1.5.5 2.1 0l1.9-1.7c.6-.5 1.4-.5 2 0l2.1 1.9c.9.8 2.1.2 2.1-.9V13.2c0-5.6-4-9.7-9.5-9.7ZM12.2 11.2a1.9 2.4 0 1 0 0 4.8 1.9 2.4 0 0 0 0-4.8Zm7.6 0a1.9 2.4 0 1 0 0 4.8 1.9 2.4 0 0 0 0-4.8Z" />
    </svg>
  )
}
