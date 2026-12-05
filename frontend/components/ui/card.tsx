import type { HTMLAttributes } from 'react'

type CardProps = HTMLAttributes<HTMLDivElement> & {
  /** Keep the historic padded default; `density` picks which of the two token paddings. */
  padded?: boolean
  /** comfortable = 20px (--card-pad-lg), compact = 16px (--card-pad). */
  density?: 'comfortable' | 'compact'
  /** default = surface + border + shadow; quiet = no shadow; plain = no chrome at all. */
  tone?: 'default' | 'quiet' | 'plain'
}

export function Card({ padded = true, density = 'comfortable', tone = 'default', className, ...props }: CardProps) {
  return (
    <div
      className={[
        'ui-card',
        padded ? (density === 'compact' ? 'ui-card--compact' : 'ui-card--padded') : '',
        tone === 'quiet' ? 'ui-card--quiet' : tone === 'plain' ? 'ui-card--plain' : '',
        className,
      ]
        .filter(Boolean)
        .join(' ')}
      {...props}
    />
  )
}

export function CardHeader({ className, ...props }: HTMLAttributes<HTMLDivElement>) {
  return <div className={['ui-card__header', className].filter(Boolean).join(' ')} {...props} />
}

export function CardTitle({ className, ...props }: HTMLAttributes<HTMLHeadingElement>) {
  return <h2 className={['ui-card__title', className].filter(Boolean).join(' ')} {...props} />
}

export function CardDescription({ className, ...props }: HTMLAttributes<HTMLParagraphElement>) {
  return <p className={['ui-card__description', className].filter(Boolean).join(' ')} {...props} />
}

export function CardContent({ className, ...props }: HTMLAttributes<HTMLDivElement>) {
  return <div className={['ui-card__content', className].filter(Boolean).join(' ')} {...props} />
}

export function CardFooter({ className, ...props }: HTMLAttributes<HTMLDivElement>) {
  return <div className={['ui-card__footer', className].filter(Boolean).join(' ')} {...props} />
}
