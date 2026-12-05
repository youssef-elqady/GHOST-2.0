import type { HTMLAttributes, ReactNode } from 'react'

type DrawerProps = HTMLAttributes<HTMLDivElement> & {
  /** Sheet title. Rendered in the sticky header. */
  title?: ReactNode
  /** Right side of the header, usually a close button. */
  actions?: ReactNode
  /** Cap the sheet's width: md is the drink-card sheet, lg is the widest. */
  width?: 'md' | 'lg'
}

/**
 * A sheet that covers most of the screen: header stays put, the body scrolls on its own,
 * and nothing scrolls sideways. Body content goes in DrawerBody so the header can stay sticky.
 */
export function Drawer({ title, actions, width = 'lg', className, children, ...props }: DrawerProps) {
  return (
    <div className={['ui-drawer', className].filter(Boolean).join(' ')} {...props}>
      <div className={`ui-drawer__sheet ui-drawer__sheet--${width}`}>
        {(title || actions) && (
          <div className="ui-drawer__header">
            {typeof title === 'string' ? <h2 className="ui-drawer__title">{title}</h2> : title}
            {actions && <div className="ui-drawer__actions">{actions}</div>}
          </div>
        )}
        <div className="ui-drawer__body">{children}</div>
      </div>
    </div>
  )
}
