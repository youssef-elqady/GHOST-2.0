'use client'

import Link from 'next/link'
import { useState } from 'react'
import { ArrowLeft } from 'lucide-react'
import { PageHeader } from '@/components/ui/page-header'
import { Empty } from '@/components/ui/empty'
import { Status, useLoad, when } from '@/components/admin-common'
import { formatDate, formatDigits, type DigitMode } from '@/lib/admin-format'
import { getIngredientLedger, type ApiIngredientLedger } from '@/lib/api-v2'
import { ledgerKindLabel, ledgerRange, ledgerReference, signedQuantity } from '@/lib/ingredient-ledger'
import { stockLabel } from '@/lib/ingredients'
import { stockMovementLabel } from '@/lib/labels'

function Stat({ label, value }: { label: string; value: string }) {
  return <div className="admin-stat-card ui-card"><p>{label}</p><strong className="admin-mono">{value}</strong></div>
}

type Props = { token: string; digits: DigitMode; timezone: string; ingredientId: string }

/**
 * The full-page movement ledger of one raw material: every delivery, every deduction per sale, every adjustment, with who did
 * it and the balance the server stored after each row. It only reads. The history is append-only and nothing here edits it.
 */
export function AdminIngredientLedger({ token, digits, timezone, ingredientId }: Props) {
  const [from, setFrom] = useState('')
  const [to, setTo] = useState('')
  const range = ledgerRange(from, to, timezone)
  const state = useLoad<ApiIngredientLedger | null>(
    () => range.invalid ? Promise.resolve(null) : getIngredientLedger(token, ingredientId, range),
    [token, ingredientId, range.from ?? '', range.to ?? '', range.invalid],
  )
  const ledger = state.data ?? null
  const d = (n: number) => formatDigits(String(Math.round(n * 1000) / 1000), digits)
  const packName = ledger?.packName?.trim() || 'عبوة'
  const packs = (n: number | null) => n === null ? null : `${d(n)} ${packName}`

  return <div className="admin-page-content" data-testid="ingredient-ledger-page">
    <PageHeader title={ledger ? `حركة ${ledger.name}` : 'حركة خامة'} description="كل توريد وكل خصم من بيع وكل تسوية، ومعاها الرصيد بعد كل حركة. السجل للقراءة بس ومبيتعدلش." />
    <Link href="/admin/ingredients" className="admin-back-link"><ArrowLeft aria-hidden="true" />العودة إلى الخامات</Link>
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />

    <div className="admin-table-tools" style={{ marginTop: 12 }}>
      <label className="admin-filter">من <input type="date" aria-label="من تاريخ" value={from} onChange={(e) => setFrom(e.target.value)} /></label>
      <label className="admin-filter">إلى <input type="date" aria-label="إلى تاريخ" value={to} onChange={(e) => setTo(e.target.value)} /></label>
      {(from || to) && <button type="button" className="admin-secondary-button" onClick={() => { setFrom(''); setTo('') }}>كل الفترة</button>}
    </div>
    {(from || to) && !range.invalid && <p className="subheading" data-testid="ledger-range-text">{from ? `من ${formatDate(from, timezone, digits)}` : 'من أول حركة'} {to ? `إلى ${formatDate(to, timezone, digits)}` : 'إلى آخر حركة'}</p>}
    {range.invalid && <p role="alert" className="admin-login-error">تاريخ النهاية قبل تاريخ البداية.</p>}

    {ledger && <>
      <div className="admin-stat-grid" data-testid="ledger-totals">
        <Stat label="الرصيد الحالي" value={stockLabel(ledger.currentStock, ledger.unit, ledger.packName, ledger.packSize, d)} />
        <Stat label="رصيد أول الفترة" value={`${d(ledger.openingBalance)} ${ledger.unit}`} />
        <Stat label="داخل" value={`${d(ledger.totalIn)} ${ledger.unit}`} />
        <Stat label="خارج" value={`${d(ledger.totalOut)} ${ledger.unit}`} />
      </div>
      {ledger.truncated && <p role="status" className="subheading">الفترة طويلة، فالمعروض أحدث ٢٠٠٠ حركة. اختار فترة أقصر لو عايز تشوف الأقدم.</p>}

      <section className="ui-card ui-card--padded" style={{ marginTop: 16 }} data-testid="ingredient-ledger">
        {ledger.rows.length === 0 ? <Empty title="لا توجد حركات" description="مفيش حركة على الخامة دي في الفترة دي." /> : <div className="admin-table-scroll"><table className="admin-data-table ledger-table">
          <thead><tr><th scope="col">التاريخ</th><th scope="col">النوع</th><th scope="col">الكمية</th><th scope="col">المرجع</th><th scope="col">بواسطة</th><th scope="col">الرصيد بعدها</th></tr></thead>
          <tbody>{ledger.rows.map((r) => <tr key={r.id} data-kind={r.kind}>
            <td>{when(r.at, timezone)}</td>
            <td><strong>{ledgerKindLabel(r.kind)}</strong>{r.movementType !== 'Purchase' && r.movementType !== 'RecipeConsumption' && r.movementType !== 'Sale' && <small className="subheading calm-block">{stockMovementLabel(r.movementType)}</small>}</td>
            <td className="admin-mono"><bdi dir="ltr">{signedQuantity(r.quantity, d)} {ledger.unit}</bdi>{r.quantityInPacks !== null && <small className="subheading calm-block"><bdi dir="ltr">{signedQuantity(r.quantityInPacks, d)} {packName}</bdi></small>}</td>
            <td>{ledgerReference(r.referenceKind, r.reference)}</td>
            <td>{r.userName ?? '—'}</td>
            <td className="admin-mono">{d(r.balanceAfter)} {ledger.unit}{r.balanceAfterInPacks !== null && <small className="subheading calm-block">{packs(r.balanceAfterInPacks)}</small>}</td>
          </tr>)}</tbody></table></div>}
      </section>
    </>}
  </div>
}
