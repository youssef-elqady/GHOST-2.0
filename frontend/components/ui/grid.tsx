import type { HTMLAttributes } from 'react'

type Space = 1 | 2 | 3 | 4 | 5 | 6 | 7

type GridProps = HTMLAttributes<HTMLDivElement> & {
  /** Column count at 1024px and up. Below 1024 the grid wraps on its floor instead. */
  columns?: 2 | 3 | 4 | 5 | 6
  /** Track floor before wrapping: sm 10rem, md 13rem (the KPI row), lg 17rem. */
  floor?: 'sm' | 'md' | 'lg'
  gap?: Space
}

/** The KPI row and every card grid: one floor below 1024, a fixed count at 1024 and up. */
export function Grid({ columns, floor = 'md', gap = 3, className, ...props }: GridProps) {
  return (
    <div
      className={[
        'ui-grid',
        `ui-grid--floor-${floor}`,
        columns ? `ui-grid--cols-${columns}` : '',
        `ui-grid--gap-${gap}`,
        className,
      ]
        .filter(Boolean)
        .join(' ')}
      {...props}
    />
  )
}
