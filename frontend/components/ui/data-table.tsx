import type { ReactNode } from 'react'

export type DataColumn<T> = {
  /** Stable key for React and for the shared column template. */
  key: string
  header: ReactNode
  render: (row: T, index: number) => ReactNode
  /** Numbers go right-aligned with tabular figures. */
  numeric?: boolean
  /** low columns are hidden below 1024px, where the table would otherwise squeeze. */
  priority?: 'high' | 'low'
  /** CSS width for this column's track, e.g. '120px' or 'minmax(0,1.4fr)'. */
  width?: string
}

type DataTableProps<T> = {
  columns: DataColumn<T>[]
  rows: T[]
  rowKey: (row: T, index: number) => string
  /** Shown in place of rows when the list is empty. */
  empty?: ReactNode
  /** Rendered above the header, inside the card. */
  caption?: ReactNode
  className?: string
  'data-testid'?: string
}

/**
 * The one table on every page. Columns come from a single template so two tables of the same
 * shape line up across screens; numbers are right-aligned and tabular; the header sticks; and
 * low-priority columns drop out below 1024px instead of forcing a sideways scroll.
 */
export function DataTable<T>({ columns, rows, rowKey, empty, caption, className, ...rest }: DataTableProps<T>) {
  const template = columns.map((c) => c.width ?? 'minmax(0, 1fr)').join(' ')
  return (
    <div className={['ui-table', className].filter(Boolean).join(' ')} data-testid={rest['data-testid']}>
      {caption && <div className="ui-table__caption">{caption}</div>}
      <div className="ui-table__scroll">
        <div className="ui-table__head" role="row" style={{ gridTemplateColumns: template }}>
          {columns.map((c) => (
            <div
              key={c.key}
              role="columnheader"
              className={['ui-table__th', c.numeric ? 'ui-table__num' : '', c.priority === 'low' ? 'ui-table__low' : '']
                .filter(Boolean)
                .join(' ')}
            >
              {c.header}
            </div>
          ))}
        </div>
        {rows.length === 0 ? (
          <div className="ui-table__empty">{empty ?? 'لا توجد بيانات'}</div>
        ) : (
          rows.map((row, i) => (
            <div
              key={rowKey(row, i)}
              role="row"
              className="ui-table__row"
              style={{ gridTemplateColumns: template }}
            >
              {columns.map((c) => (
                <div
                  key={c.key}
                  role="cell"
                  className={['ui-table__td', c.numeric ? 'ui-table__num' : '', c.priority === 'low' ? 'ui-table__low' : '']
                    .filter(Boolean)
                    .join(' ')}
                >
                  {c.render(row, i)}
                </div>
              ))}
            </div>
          ))
        )}
      </div>
    </div>
  )
}
