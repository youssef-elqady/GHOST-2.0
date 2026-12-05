import type { HTMLAttributes } from 'react'

type Space = 1 | 2 | 3 | 4 | 5 | 6 | 7

type StackProps = HTMLAttributes<HTMLDivElement> & {
  /** Vertical rhythm between children. Token step 1-7 (4 8 12 16 24 32 48). */
  gap?: Space
  /** Lay children out in a row instead of a column. */
  row?: boolean
  /** Let children wrap onto a second line (row only). */
  wrap?: boolean
  align?: 'start' | 'center' | 'end' | 'stretch'
  justify?: 'start' | 'center' | 'end' | 'between'
}

/** Layout only: the spacing between children is a token step, never a number in the markup. */
export function Stack({ gap = 3, row = false, wrap = false, align, justify, className, ...props }: StackProps) {
  return (
    <div
      className={[
        'ui-stack',
        `ui-stack--gap-${gap}`,
        row ? 'ui-stack--row' : '',
        wrap ? 'ui-stack--wrap' : '',
        align ? `ui-stack--align-${align}` : '',
        justify ? `ui-stack--justify-${justify}` : '',
        className,
      ]
        .filter(Boolean)
        .join(' ')}
      {...props}
    />
  )
}
