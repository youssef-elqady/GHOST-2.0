'use client'

import { useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Empty } from '@/components/ui/empty'
import { Status, useLoad } from '@/components/admin-common'
import { formatCurrency, formatDigits, type DigitMode } from '@/lib/admin-format'
import { createIngredient, getIngredientUsage, listIngredients, setIngredientUnit, type ApiIngredient, type ApiIngredientUsage, type IngredientUnitKindName } from '@/lib/api-v2'
import { baseUnitFor, packCost, stockLabel, unitKindLabel } from '@/lib/ingredients'
import { translateServerMessage } from '@/lib/server-messages'
import styles from '@/components/admin-ingredients.module.css'

type Props = { token: string; digits: DigitMode }

const kinds: { value: IngredientUnitKindName; label: string }[] = [
  { value: 'Weight', label: 'وزن (جم)' },
  { value: 'Volume', label: 'حجم (مل)' },
  { value: 'Piece', label: 'قطعة' },
]

/**
 * The ingredients module (owner's ruling 3 Dec 22:46): its own page and its own cycle, not the products list with a flag.
 * Each ingredient is measured in its own base unit with its own pack, so milk arrives by the litre carton and tea by the
 * 250 g pack. The page also says where each ingredient is used, and what one pack of it costs.
 */
export function AdminIngredients({ token, digits }: Props) {
  const [tick, setTick] = useState(0)
  const state = useLoad<ApiIngredient[]>(() => listIngredients(token), [token, tick])
  const rows = state.data ?? []
  const [name, setName] = useState('')
  const [kind, setKind] = useState<IngredientUnitKindName>('Weight')
  const [packName, setPackName] = useState('')
  const [packSize, setPackSize] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [usage, setUsage] = useState<{ id: string; name: string; rows: ApiIngredientUsage[] } | null>(null)
  const [unitFor, setUnitFor] = useState<string | null>(null)
  const [unitKind, setUnitKind] = useState<IngredientUnitKindName>('Weight')
  const [unitPackName, setUnitPackName] = useState('')
  const [unitPackSize, setUnitPackSize] = useState('')

  const d = (n: number) => formatDigits(String(Math.round(n * 1000) / 1000), digits)
  const money = (n: number) => formatCurrency(n, digits)
  const fail = (reason: unknown) => setError(translateServerMessage(reason instanceof Error ? reason.message : '') ?? (reason instanceof Error ? reason.message : 'تعذر إكمال العملية.'))

  async function add(e: React.FormEvent) {
    e.preventDefault()
    if (busy || !name.trim()) return
    setBusy(true); setError('')
    try {
      const created = await createIngredient(token, { name: name.trim(), unitKind: kind })
      const size = packSize.trim() === '' ? null : Number(packSize)
      if (packName.trim() || size) await setIngredientUnit(token, created.id, { kind, packName: packName.trim() || null, packSize: size })
      setName(''); setPackName(''); setPackSize('')
      setTick((t) => t + 1)
    } catch (reason) { fail(reason) } finally { setBusy(false) }
  }

  async function saveUnit(row: ApiIngredient) {
    if (busy) return
    setBusy(true); setError('')
    try {
      const size = unitPackSize.trim() === '' ? null : Number(unitPackSize)
      await setIngredientUnit(token, row.id, { kind: unitKind, packName: unitPackName.trim() || null, packSize: size })
      setUnitFor(null); setTick((t) => t + 1)
    } catch (reason) { fail(reason) } finally { setBusy(false) }
  }

  async function showUsage(row: ApiIngredient) {
    setError('')
    try { setUsage({ id: row.id, name: row.name, rows: await getIngredientUsage(token, row.id) }) } catch (reason) { fail(reason) }
  }

  return <div className="admin-page-content">
    <PageHeader title="الخامات" description="كل خامة بوحدتها وعبوتها: التوريد والمخزون والتكلفة والوصفات كلها على نفس الوحدة." />
    <Status loading={state.loading} error={state.error} errorDetails={state.errorDetails} />
    {error && <p role="alert" className="admin-login-error">{error}</p>}

    <section className={`ui-card ui-card--padded ${styles.card}`}>
      <div className={styles.head}><h2>خامة جديدة</h2></div>
      <p className="subheading">اختار الوحدة اللي بتتقاس بيها الخامة، ولو بتوصلك في عبوة اكتب اسم العبوة واللي جواها. المخزون والتكلفة هيتحسبوا على الوحدة الأساسية، والعبوة تفضل زي ما بتشتريها.</p>
      <form onSubmit={add} className={`form-grid ${styles.form}`} aria-label="خامة جديدة">
        <div><label htmlFor="ing-name">اسم الخامة</label><input id="ing-name" value={name} maxLength={150} onChange={(e) => setName(e.target.value)} placeholder="لبن، سكر، شاي، عسل" /></div>
        <div><label htmlFor="ing-kind">الوحدة</label>
          <select id="ing-kind" value={kind} onChange={(e) => setKind(e.target.value as IngredientUnitKindName)}>{kinds.map((k) => <option key={k.value} value={k.value}>{k.label}</option>)}</select></div>
        <div><label htmlFor="ing-pack">اسم العبوة (اختياري)</label><input id="ing-pack" value={packName} maxLength={30} onChange={(e) => setPackName(e.target.value)} placeholder="كرتونة، باكو، برطمان" /></div>
        <div><label htmlFor="ing-pack-size">اللي في العبوة ({baseUnitFor(kind)})</label><input id="ing-pack-size" inputMode="decimal" value={packSize} onChange={(e) => setPackSize(e.target.value)} placeholder={kind === 'Weight' ? '250' : kind === 'Volume' ? '1000' : '12'} /></div>
        <div className={styles.submit}><button type="submit" className="primary-button" disabled={busy || !name.trim()}>إضافة الخامة</button></div>
      </form>
    </section>

    <section className={`ui-card ui-card--padded ${styles.card}`} data-testid="ingredients-table">
      <div className={styles.head}><h2>الخامات</h2><span>{rows.length} خامة</span></div>
      {rows.length === 0 ? <Empty title="لا توجد خامات" description="أضف أول خامة من الفورم فوق: اسمها ووحدتها وعبوتها." /> : <div className={`admin-table-scroll ${styles.table}`}><table className="admin-data-table">
        <thead><tr><th scope="col">الخامة</th><th scope="col">الوحدة</th><th scope="col">العبوة</th><th scope="col">المخزون</th><th scope="col">تكلفة الوحدة</th><th scope="col">تكلفة العبوة</th><th scope="col">تستخدم في</th><th scope="col" /></tr></thead>
        <tbody>{rows.map((r) => <tr key={r.id}>
          <td><strong>{r.name}</strong></td>
          <td className={styles.unit}>{r.unitKind ? `${unitKindLabel(r.unitKind)} · ${r.unit}` : `${r.unit} (بدون تعريف)`}</td>
          <td className={styles.muted}>{r.packName && r.packSize ? `${r.packName} · ${d(r.packSize)} ${r.unit}` : '—'}</td>
          <td className={styles.num}>{stockLabel(r.stockQuantity, r.unit, r.packName, r.packSize, d)}</td>
          <td className={`admin-mono ${styles.num}`}>{r.avgCost > 0 ? `${money(r.avgCost)} / ${r.unit}` : <span className={styles.muted}>بدون تكلفة</span>}</td>
          <td className={`admin-mono ${styles.num}`}>{(() => { const c = packCost(r.avgCost, r.packSize); return c === null ? '—' : money(c) })()}</td>
          <td>{r.usedInDrinks === 0 ? <span className={styles.muted}>لا تُستخدم</span> : <button type="button" className="admin-secondary-button" onClick={() => void showUsage(r)}>{formatDigits(String(r.usedInDrinks), digits)} مشروب</button>}</td>
          <td><div className={styles.actions}>
            <button type="button" className="admin-secondary-button" onClick={() => { setUnitFor(unitFor === r.id ? null : r.id); setUnitKind(r.unitKind ?? 'Weight'); setUnitPackName(r.packName ?? ''); setUnitPackSize(r.packSize === null ? '' : String(r.packSize)) }}>الوحدة والعبوة</button>
            {unitFor === r.id && <div className={styles.editForm}>
              <label>الوحدة<select aria-label={`وحدة ${r.name}`} value={unitKind} onChange={(e) => setUnitKind(e.target.value as IngredientUnitKindName)}>{kinds.map((k) => <option key={k.value} value={k.value}>{k.label}</option>)}</select></label>
              <label>اسم العبوة<input aria-label={`عبوة ${r.name}`} value={unitPackName} maxLength={30} onChange={(e) => setUnitPackName(e.target.value)} /></label>
              <label>اللي في العبوة ({baseUnitFor(unitKind)})<input aria-label={`حجم عبوة ${r.name}`} inputMode="decimal" value={unitPackSize} onChange={(e) => setUnitPackSize(e.target.value)} /></label>
              <button type="button" className="primary-button" disabled={busy} onClick={() => void saveUnit(r)}>حفظ</button>
            </div>}
          </div></td>
        </tr>)}</tbody></table></div>}
    </section>

    {usage && <section className={`ui-card ui-card--padded ${styles.card}`} data-testid="ingredient-usage">
      <div className={styles.head}><h2>فين بتتستخدم: {usage.name}</h2><span>{usage.rows.length} مشروب</span></div>
      {usage.rows.length === 0 ? <p>مفيش مشروب بيستخدمها حاليًا.</p> : <div className={`admin-table-scroll ${styles.table}`}><table className="admin-data-table">
        <thead><tr><th scope="col">المشروب</th><th scope="col">الكمية في الكوب</th><th scope="col">تكلفتها في الكوب</th></tr></thead>
        <tbody>{usage.rows.map((u) => <tr key={u.drinkId}><td>{u.drinkName}</td><td className={styles.num}>{`${d(u.quantity)} ${u.unit}`}</td><td className={`admin-mono ${styles.num}`}>{money(u.lineCost)}</td></tr>)}</tbody></table></div>}
      <div className={styles.close}><button type="button" className="admin-secondary-button" onClick={() => setUsage(null)}>إغلاق</button></div>
    </section>}
  </div>
}
