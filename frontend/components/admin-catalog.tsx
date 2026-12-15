'use client'

import { Fragment, useState } from 'react'
import { PageHeader } from '@/components/ui/page-header'
import { Button } from '@/components/ui/button'
import { Badge } from '@/components/ui/badge'
import { Empty } from '@/components/ui/empty'
import { Status, useLoad } from '@/components/admin-common'
import { useConfirm } from '@/components/confirm-dialog'
import { ErrorDetails } from '@/components/error-details'
import { useToast } from '@/components/toast'
import { IconByKey, ICONS } from '@/components/product-thumb'
import { formatCurrency, type DigitMode } from '@/lib/admin-format'
import row from '@/components/admin-row-list.module.css'
import styles from '@/components/admin-catalog.module.css'
import { approveRecipe, createCategory, createIngredient, deleteCategory, getCategories, getDrinkCosts, getRecipe, moveCategoryProducts, removeRecipeLine, setRecipeLine, updateCategory, type ApiCategory } from '@/lib/api-v2'
import { setProductPrepSteps, createProduct, listAllProducts } from '@/lib/ghost-api'
import { parseMoney } from '@/lib/money'
import { ALL_CATEGORIES } from '@/lib/categories'
import { rawErrorDetails } from '@/lib/error-details'

type Props = { token: string; digits: DigitMode; timezone: string }
const unitLabel: Record<string, string> = { kg: 'كيلو', g: 'جرام', l: 'لتر', ml: 'مل', piece: 'قطعة' }
const units = Object.keys(unitLabel)

/** Admin: POS categories (name, icon, hide, delete or move), new ingredients, and the recipe of each drink. Everything is collapsed to one row until opened. */
export function AdminCatalog({ token, digits }: Props) {
  const [tab, setTab] = useState<'cats' | 'ings' | 'recipes'>('cats')
  const [tick, setTick] = useState(0)
  const bump = () => setTick((t) => t + 1)
  const err = useErr()
  return <div className={`admin-page-content ${row.screen}`}>
    <PageHeader title="الأقسام والخامات" description="الأقسام اللي بتظهر في الكاشير، الخامات، ومكونات كل مشروب. الخامة بتتخصم من المخزون مع كل بيع حسب الوصفة." />
    <div className="section-tabs" role="tablist" aria-label="الأقسام والخامات">
      {([['cats', 'الأقسام'], ['ings', 'الخامات'], ['recipes', 'مكونات المشروبات']] as const).map(([k, l]) => <button key={k} type="button" role="tab" aria-selected={tab === k} className={tab === k ? 'is-active' : ''} onClick={() => setTab(k)}>{l}</button>)}
    </div>
    {err.node}
    {tab === 'cats' && <Categories token={token} tick={tick} bump={bump} err={err} />}
    {tab === 'ings' && <Ingredients token={token} digits={digits} tick={tick} bump={bump} err={err} />}
    {tab === 'recipes' && <Recipes token={token} digits={digits} tick={tick} err={err} />}
  </div>
}

type Err = { node: React.ReactNode; run: (fn: () => Promise<unknown>, ok?: string) => Promise<boolean> }
function useErr(): Err {
  const [error, setError] = useState(''); const [details, setDetails] = useState<string | undefined>(); const toast = useToast()
  return {
    node: error ? <p role="alert" className="admin-login-error">{error}<ErrorDetails text={details} /></p> : null,
    run: async (fn, ok) => {
      setError(''); setDetails(undefined)
      try { await fn(); if (ok) toast.success(ok); return true } catch (e) { setError(e instanceof Error ? e.message : 'تعذر الحفظ.'); setDetails(rawErrorDetails(e)); return false }
    },
  }
}

function IconPicker({ value, onChange }: { value: string; onChange: (k: string) => void }) {
  return <div className={styles.iconPicker} role="radiogroup" aria-label="الأيقونة">
    {Object.keys(ICONS).map((k) => <button key={k} type="button" role="radio" aria-checked={value === k} aria-label={k} className={`pos-tile ui-button ui-button--secondary ui-button--sm ${styles.iconTile} ${value === k ? 'is-active' : ''}`} onClick={() => onChange(k)}><IconByKey iconKey={k} size={20} /></button>)}
  </div>
}

function Categories({ token, tick, bump, err }: { token: string; tick: number; bump: () => void; err: Err }) {
  const cats = useLoad(() => getCategories(token), [tick, token])
  const products = useLoad(() => listAllProducts(token), [tick, token])
  const [open, setOpen] = useState<string | null>(null)
  const [newName, setNewName] = useState(''); const [newIcon, setNewIcon] = useState('package'); const [adding, setAdding] = useState(false)
  const list = cats.data ?? []
  return <>
    <Status loading={cats.loading} error={cats.error} errorDetails={cats.errorDetails} />
    {cats.data && <section className={styles.panel}>
      <div className={row.toolbar}>
        <div className={row.heading}><h2>الأقسام</h2><span className={row.count}>{list.length} قسم</span></div>
        <span className={row.spacer} />
        <Button size="sm" variant="secondary" aria-expanded={adding} onClick={() => setAdding(!adding)}><strong>+ قسم جديد</strong>{' '}<span aria-hidden="true">{adding ? '▴' : '▾'}</span></Button>
      </div>
      {adding && <div className={styles.formCard}>
        <label className={styles.field}><span className={styles.fieldLabel}>اسم القسم</span><input aria-label="اسم القسم الجديد" placeholder="اسم القسم" value={newName} onChange={(e) => setNewName(e.target.value)} /></label>
        <div className={styles.field}><span className={styles.fieldLabel}>الأيقونة</span><IconPicker value={newIcon} onChange={setNewIcon} /></div>
        <div className={styles.actions}><Button size="sm" disabled={newName.trim() === ''} onClick={() => void err.run(() => createCategory(token, { name: newName, iconKey: newIcon }), 'أُضيف القسم').then((ok) => { if (ok) { setNewName(''); setAdding(false); bump() } })}>إضافة قسم</Button></div>
      </div>}
      {list.length === 0 ? <Empty title="لا توجد أقسام" description="أضف قسمًا." /> : <div className={`${row.list} ${styles.colsCategory}`}>
        <div className={row.head}><span>القسم</span><span>المنتجات</span><span>الحالة</span><span /></div>
        {list.map((c) => <CategoryRow key={c.id} c={c} all={list} token={token} err={err} bump={bump} open={open === c.id} onToggle={() => setOpen(open === c.id ? null : c.id)} products={(products.data ?? []).filter((p) => !p.isIngredient && p.category.trim() === c.name)} />)}
      </div>}
    </section>}
  </>
}

function CategoryRow({ c, all, token, err, bump, open, onToggle, products }: { c: ApiCategory; all: ApiCategory[]; token: string; err: Err; bump: () => void; open: boolean; onToggle: () => void; products: { id: string; name: string }[] }) {
  const [name, setName] = useState(c.name); const [icon, setIcon] = useState(c.iconKey)
  const [moveTo, setMoveTo] = useState(''); const [drink, setDrink] = useState(''); const [price, setPrice] = useState('')
  const others = all.filter((x) => x.id !== c.id)
  return <Fragment>
    <button type="button" className={`${row.row} ${styles.rowButton}`} onClick={onToggle} aria-expanded={open} data-testid={`cat-${c.builtInKey ?? c.id}`}>
      <span className={row.name} title={c.name}><IconByKey iconKey={c.iconKey} size={20} />{c.name}</span>
      <span className={row.num}>{products.length} منتج</span>
      <span className={row.statusCell}>{c.isHidden ? <Badge tone="warning" dot>مخفي</Badge> : <Badge tone="success" dot>ظاهر</Badge>}</span>
      <span className={row.action} aria-hidden="true">{open ? '▴' : '▾'}</span>
    </button>
    {open && <div className={styles.detail}>
      <label className={styles.field}><span className={styles.fieldLabel}>الاسم</span><input value={name} onChange={(e) => setName(e.target.value)} /></label>
      <div className={styles.field}><span className={styles.fieldLabel}>الأيقونة</span><IconPicker value={icon} onChange={setIcon} /></div>
      <div className={styles.actions}>
        <Button size="sm" disabled={name.trim() === '' || (name === c.name && icon === c.iconKey)} onClick={() => void err.run(() => updateCategory(token, c.id, { name, iconKey: icon }), 'اتحفظ القسم').then((ok) => ok && bump())}>حفظ</Button>
        <Button size="sm" variant="secondary" onClick={() => void err.run(() => updateCategory(token, c.id, { isHidden: !c.isHidden }), c.isHidden ? 'ظهر القسم' : 'اتخفى القسم').then((ok) => ok && bump())}>{c.isHidden ? 'إظهار' : 'إخفاء'}</Button>
        {c.builtInKey === null && <Button size="sm" variant="secondary" onClick={() => void err.run(() => deleteCategory(token, c.id), 'اتخفى القسم').then((ok) => ok && bump())}>إخفاء القسم (لو فاضي)</Button>}
      </div>
      <div className={styles.actions}>
        <select aria-label="انقل منتجات هذا القسم إلى" value={moveTo} onChange={(e) => setMoveTo(e.target.value)}><option value="">انقل كل المنتجات إلى…</option>{others.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}</select>
        <Button size="sm" variant="secondary" disabled={!moveTo || products.length === 0} onClick={() => void err.run(() => moveCategoryProducts(token, c.id, moveTo), 'اتنقلت المنتجات').then((ok) => ok && bump())}>نقل</Button>
      </div>
      <div className={styles.actions}>
        <input aria-label="مشروب جديد في هذا القسم" placeholder="مشروب/منتج جديد في القسم" value={drink} onChange={(e) => setDrink(e.target.value)} />
        <input aria-label="سعر البيع" inputMode="decimal" dir="ltr" placeholder="السعر" value={price} onChange={(e) => setPrice(e.target.value)} className={styles.priceInput} />
        <Button size="sm" disabled={drink.trim() === '' || !Number.isFinite(parseMoney(price)) || parseMoney(price) <= 0} onClick={() => void err.run(() => createProduct(token, { name: drink, category: c.name, unit: 'piece', salePrice: parseMoney(price), trackStock: false }), 'اتضاف المنتج').then((ok) => { if (ok) { setDrink(''); setPrice(''); bump() } })}>إضافة منتج</Button>
      </div>
    </div>}
  </Fragment>
}

function Ingredients({ token, digits, tick, bump, err }: { token: string; digits: DigitMode; tick: number; bump: () => void; err: Err }) {
  const all = useLoad(() => listAllProducts(token), [tick, token])
  const [name, setName] = useState(''); const [unit, setUnit] = useState('kg')
  const [drinkId, setDrinkId] = useState(''); const [qty, setQty] = useState(''); const [adding, setAdding] = useState(false)
  const m = (v: number) => formatCurrency(v, digits)
  const ings = (all.data ?? []).filter((p) => p.isIngredient)
  const drinks = (all.data ?? []).filter((p) => !p.isIngredient)
  const qn = parseMoney(qty)
  const needQty = drinkId !== ''
  const valid = name.trim() !== '' && (!needQty || (Number.isFinite(qn) && qn > 0))
  return <>
    <Status loading={all.loading} error={all.error} errorDetails={all.errorDetails} />
    <section className={styles.panel}>
      <div className={row.toolbar}>
        <div className={row.heading}><h2>الخامات</h2><span className={row.count}>{ings.length} خامة</span></div>
        <span className={row.spacer} />
        <Button size="sm" variant="secondary" aria-expanded={adding} onClick={() => setAdding(!adding)}><strong>+ خامة جديدة</strong>{' '}<span aria-hidden="true">{adding ? '▴' : '▾'}</span></Button>
      </div>
      {adding && <div className={styles.formCard}>
        <label className={styles.field}><span className={styles.fieldLabel}>اسم الخامة</span><input aria-label="اسم الخامة" placeholder="اسم الخامة" value={name} onChange={(e) => setName(e.target.value)} /></label>
        <label className={styles.field}><span className={styles.fieldLabel}>الوحدة</span><select aria-label="وحدة الخامة" value={unit} onChange={(e) => setUnit(e.target.value)}>{units.map((u) => <option key={u} value={u}>{unitLabel[u]}</option>)}</select></label>
        <label className={styles.field}><span className={styles.fieldLabel}>داخلة في مشروب</span><select aria-label="داخلة في مشروب" value={drinkId} onChange={(e) => setDrinkId(e.target.value)}><option value="">داخلة في مشروب (اختياري)</option>{drinks.map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}</select></label>
        {needQty && <label className={styles.field}><span className={styles.fieldLabel}>الكمية في المشروب الواحد</span><input aria-label="الكمية في المشروب الواحد" inputMode="decimal" dir="ltr" placeholder={`الكمية (${unitLabel[unit]})`} value={qty} onChange={(e) => setQty(e.target.value)} className={styles.qtyInput} /></label>}
        <div className={styles.actions}><Button size="sm" disabled={!valid} onClick={() => void err.run(async () => { const i = await createIngredient(token, { name, unit }); if (drinkId) await setRecipeLine(token, drinkId, i.id, qn) }, 'اتضافت الخامة').then((ok) => { if (ok) { setName(''); setQty(''); setDrinkId(''); setAdding(false); bump() } })}>إضافة خامة</Button></div>
      </div>}
      {ings.length === 0 && all.data ? <Empty title="لا توجد خامات" description="أضف خامة، وبعدها اشتريها من صفحة الخامات في المخزون." /> : <div className={`${row.list} ${styles.colsIngredient}`}>
        <div className={row.head}><span>الخامة</span><span>الوحدة</span><span>المخزون</span><span>متوسط التكلفة</span></div>
        {ings.map((i) => <div key={i.id} className={row.row}>
          <span className={row.name} title={i.name}>{i.name}</span>
          <span className={row.num}>{unitLabel[i.unit] ?? i.unit}</span>
          <span className={`${row.num} ${i.stockQuantity < 0 ? styles.neg : ''}`}>{i.stockQuantity}{i.stockQuantity < 0 ? ' (ناقص)' : ''}</span>
          <span className={`${row.num} ${styles.costLine}`}>متوسط التكلفة {m(i.avgCost)}</span>
        </div>)}
      </div>}
    </section>
  </>
}

/**
 * A new drink in one screen: its name, price, category and recipe. "انسخ وصفة" copies an existing drink's lines first,
 * so a mix or a variant is a few edits instead of retyping every ingredient.
 */
function NewDrink({ token, err, onCreated }: { token: string; err: Err; onCreated: () => void }) {
  const all = useLoad(() => listAllProducts(token), [token])
  const [open, setOpen] = useState(false)
  const [name, setName] = useState('')
  const [category, setCategory] = useState('')
  const [price, setPrice] = useState('')
  const [lines, setLines] = useState<{ ingredientId: string; name: string; quantity: string }[]>([])
  const [copyFrom, setCopyFrom] = useState('')
  const [pick, setPick] = useState('')
  const [busy, setBusy] = useState(false)
  const [msg, setMsg] = useState('')
  const drinks = (all.data ?? []).filter((p) => !p.isIngredient)
  const ingredientOptions = (all.data ?? []).filter((p) => p.isIngredient || p.status === 'Active')
  const money = Number(price)
  const ready = name.trim().length > 0 && category.trim().length > 0 && Number.isFinite(money) && money > 0
  async function copy() {
    if (!copyFrom) return
    const source = await getRecipe(token, copyFrom)
    const byId = new Map((all.data ?? []).map((p) => [p.id, p]))
    setLines(source.lines.map((l) => ({ ingredientId: l.ingredientId, name: l.ingredientName ?? byId.get(l.ingredientId)?.name ?? 'خامة', quantity: String(l.quantity) })))
    setMsg(`اتنسخت وصفة ${drinks.find((d) => d.id === copyFrom)?.name ?? 'المشروب'}: ${source.lines.length} خامة. عدّل اللي تحبه.`)
  }
  async function save() {
    if (!ready || busy) return
    setBusy(true); setMsg('')
    try {
      const created = await createProduct(token, { name: name.trim(), category: category.trim(), unit: 'كوب', salePrice: money, trackStock: false })
      const wanted = lines.filter((l) => parseMoney(l.quantity) > 0)
      for (const line of wanted) await setRecipeLine(token, created.id, line.ingredientId, parseMoney(line.quantity))
      setMsg(`اتضاف ${created.name} بسعر ${money} و${wanted.length} خامة في وصفته. هتلاقيه في قائمة المشروبات على طول.`)
      setName(''); setPrice(''); setLines([]); setCopyFrom(''); setPick('')
      onCreated()
    } catch (e) { setMsg(e instanceof Error ? e.message : 'تعذر إضافة المشروب.') }
    finally { setBusy(false) }
  }
  return <details className="ui-card ui-card--padded" data-testid="new-drink" open={open} onToggle={(e) => setOpen((e.target as HTMLDetailsElement).open)}>
    <summary><strong>منتج جديد (مشروب)</strong></summary>
    <div className={styles.formCard}>
      <label className={styles.field}><span className={styles.fieldLabel}>اسم المشروب</span><input value={name} onChange={(e) => setName(e.target.value)} data-testid="new-drink-name" /></label>
      <label className={styles.field}><span className={styles.fieldLabel}>الفئة</span><select value={category} onChange={(e) => setCategory(e.target.value)} data-testid="new-drink-category"><option value="">اختر الفئة</option>{ALL_CATEGORIES.map((c) => <option key={c} value={c}>{c}</option>)}</select></label>
      <label className={styles.field}><span className={styles.fieldLabel}>سعر البيع</span><input inputMode="decimal" value={price} onChange={(e) => setPrice(e.target.value)} data-testid="new-drink-price" /></label>
      <div className={styles.field}>
        <span className={styles.fieldLabel}>انسخ وصفة من مشروب موجود (اختياري)</span>
        <div className={styles.actions}>
          <select value={copyFrom} onChange={(e) => setCopyFrom(e.target.value)} data-testid="new-drink-copy-from"><option value="">بدون نسخ</option>{drinks.map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}</select>
          <Button size="sm" variant="secondary" disabled={!copyFrom} onClick={() => void copy()} data-testid="new-drink-copy">انسخ</Button>
        </div>
      </div>
      {lines.map((l, at) => <div key={l.ingredientId} className={styles.actions}>
        <strong>{l.name}</strong>
        <input aria-label={`كمية ${l.name}`} inputMode="decimal" dir="ltr" value={l.quantity} className={styles.qtyInput} onChange={(e) => setLines((cur) => cur.map((x, i) => i === at ? { ...x, quantity: e.target.value } : x))} />
        <Button size="sm" variant="secondary" onClick={() => setLines((cur) => cur.filter((_, i) => i !== at))}>إخراج</Button>
      </div>)}
      <div className={styles.actions}>
        <select aria-label="خامة" value={pick} onChange={(e) => setPick(e.target.value)} data-testid="new-drink-ingredient"><option value="">أضف خامة</option>{ingredientOptions.map((i) => <option key={i.id} value={i.id}>{i.name}</option>)}</select>
        <Button size="sm" variant="secondary" disabled={!pick} onClick={() => { const ing = (all.data ?? []).find((p) => p.id === pick); if (ing && !lines.some((l) => l.ingredientId === ing.id)) setLines((cur) => [...cur, { ingredientId: ing.id, name: ing.name, quantity: '' }]); setPick('') }}>أضف للوصفة</Button>
      </div>
      <div className={styles.actions}><Button size="sm" disabled={!ready || busy} onClick={() => void save()} data-testid="new-drink-save">{busy ? 'جارٍ الحفظ…' : 'أضف المشروب'}</Button></div>
      {msg && <p className="subheading" role="status" data-testid="new-drink-msg">{msg}</p>}
      <p className="subheading">السعر والوصفة بيتحفظوا مع بعض. المشروب بيظهر للكاشير على طول، والخامات بتنقص من المخزون بعد ما تعتمد الوصفة.</p>
    </div>
  </details>
}

function Recipes({ token, digits, tick, err }: { token: string; digits: DigitMode; tick: number; err: Err }) {
  const confirm = useConfirm()
  const all = useLoad(() => listAllProducts(token), [tick, token])
  const [drinkId, setDrinkId] = useState(''); const [rev, setRev] = useState(0); const [prepText, setPrepText] = useState('')
  const [ingId, setIngId] = useState(''); const [qty, setQty] = useState('')
  const recipe = useLoad(() => (drinkId ? getRecipe(token, drinkId) : Promise.resolve(null)), [drinkId, rev, token])
  const m = (v: number) => formatCurrency(v, digits)
  const drinks = (all.data ?? []).filter((p) => !p.isIngredient)
  // A product that is sold on its own (a can of soda) can also be poured into a drink: it keeps one stock row.
  const ingredientOptions = (all.data ?? []).filter((p) => p.isIngredient || p.status === 'Active')
  const qn = parseMoney(qty)
  const price = drinks.find((d) => d.id === drinkId)?.salePrice ?? 0
  return <>
    <Status loading={all.loading} error={all.error} errorDetails={all.errorDetails} />
    <NewDrink token={token} err={err} onCreated={() => setRev((r) => r + 1)} />
    <div className={styles.card}><DrinkCosts token={token} digits={digits} tick={tick + rev} /></div>
    <section className={styles.panel}>
      <div className={row.toolbar}>
        <div className={row.heading}><h2>مكونات المشروب</h2><span className={row.count}>{drinks.length} مشروب</span></div>
        <span className={row.spacer} />
        <label className={styles.field}><span className={styles.fieldLabel}>المشروب</span><select aria-label="المشروب" value={drinkId} onChange={(e) => { setDrinkId(e.target.value); setPrepText((all.data ?? []).find((d) => d.id === e.target.value)?.prepSteps ?? '') }}><option value="">اختر المشروب</option>{drinks.map((d) => <option key={d.id} value={d.id}>{d.name}</option>)}</select></label>
      </div>
      {drinkId && <Status loading={recipe.loading} error={recipe.error} errorDetails={recipe.errorDetails} />}
      {drinkId && recipe.data && <>
        {recipe.data.lines.length === 0 ? <Empty title="لا توجد مكونات" description="أضف الخامات اللي بتدخل في المشروب." /> : <div className={`${row.list} ${styles.colsRecipeLine}`}>
          <div className={row.head}><span>الخامة</span><span>الكمية</span><span>التكلفة</span><span /></div>
          {recipe.data.lines.map((l) => <div key={l.ingredientId} className={row.row}>
            <span className={row.name} title={l.ingredientName}>{l.ingredientName}</span>
            <span className={row.num}>{l.quantity} {unitLabel[l.unit] ?? l.unit}</span>
            <span className={row.num}>{m(l.lineCost)}</span>
            <span className={row.action}><Button size="sm" variant="secondary" onClick={() => void err.run(() => removeRecipeLine(token, drinkId, l.ingredientId), 'اتشالت الخامة من الوصفة').then((ok) => ok && setRev((r) => r + 1))}>إخراج</Button></span>
          </div>)}
        </div>}
        <label className={styles.prepField}><span className={styles.fieldLabel}>طريقة تحضير المشروب (تظهر للستاف على بطاقة الصنف، وفاضية = نص القسم)</span>
          <textarea aria-label="طريقة تحضير المشروب" data-testid="product-prep-steps" value={prepText} onChange={(e) => setPrepText(e.target.value)} rows={4} />
        </label>
        <div className={styles.actions}><Button size="sm" onClick={() => void err.run(() => setProductPrepSteps(token, drinkId, prepText.trim() || null), 'اتحفظت طريقة التحضير')}>حفظ طريقة التحضير</Button></div>
        <p className={styles.costSummary} data-testid="recipe-cost"><span>تكلفة المشروب <b>{m(recipe.data.totalCost)}</b></span><span>سعر البيع <b>{m(price)}</b></span><span>الفرق <b>{m(price - recipe.data.totalCost)}</b></span></p>
        {recipe.data.lines.length > 0 && recipe.data.recipeStatus !== 'Approved' && <div className={`${styles.actions} ${styles.stackTop}`} data-testid="recipe-draft">
          <span className={styles.costLine}>الوصفة مسودة: مكوناتها مش بتتخصم من المخزون لحد ما توزنها وتجربها وتعتمدها.</span>
          <Button size="sm" onClick={() => void confirm({ title: 'اعتماد الوصفة', confirmLabel: 'اعتماد', message: `اعتماد وصفة ${drinks.find((d) => d.id === drinkId)?.name ?? 'المشروب'}؟ من أول بيعة بعد كده مكوناتها هتتخصم من المخزون.` }).then((okay) => { if (okay) void err.run(() => approveRecipe(token, drinkId), 'اتعتمدت الوصفة').then((ok) => ok && setRev((r) => r + 1)) })} data-testid="recipe-approve">اعتماد الوصفة</Button>
        </div>}
        {recipe.data.recipeStatus === 'Approved' && <p className="subheading" data-testid="recipe-approved">الوصفة معتمدة: مكوناتها بتتخصم من المخزون مع كل بيعة.</p>}
        <div className={`${styles.actions} ${styles.stackTop}`}>
          <select aria-label="الخامة" value={ingId} onChange={(e) => setIngId(e.target.value)}><option value="">اختر الخامة</option>{ingredientOptions.map((i) => <option key={i.id} value={i.id}>{i.name} ({unitLabel[i.unit] ?? i.unit}){i.isIngredient ? '' : ' - يُباع'}</option>)}</select>
          <input aria-label="الكمية" inputMode="decimal" dir="ltr" placeholder="الكمية" value={qty} onChange={(e) => setQty(e.target.value)} className={styles.qtyInput} />
          <Button size="sm" disabled={!ingId || !Number.isFinite(qn) || qn <= 0} onClick={() => void err.run(() => setRecipeLine(token, drinkId, ingId, qn), 'اتحفظ المكوّن').then((ok) => { if (ok) { setQty(''); setIngId(''); setRev((r) => r + 1) } })}>إضافة / تعديل</Button>
        </div>
      </>}
    </section>
  </>
}

/** Every drink with its total cost. Collapsed: the arrow opens the line-by-line cost (ingredients, sugar, cup, lid, straw, napkin: whatever the recipe holds). Admin only. */
function DrinkCosts({ token, digits, tick }: { token: string; digits: DigitMode; tick: number }) {
  const costs = useLoad(() => getDrinkCosts(token), [tick, token])
  const [open, setOpen] = useState<string | null>(null)
  const m = (v: number) => formatCurrency(v, digits)
  if (costs.loading || !costs.data || costs.data.length === 0) return <Status loading={costs.loading} error={costs.error} errorDetails={costs.errorDetails} />
  return <section className={styles.panel} data-testid="drink-costs">
    <div className={row.toolbar}>
      <div className={row.heading}><h2>تكلفة كل مشروب علينا</h2><span className={row.count}>{costs.data.length} مشروب</span></div>
    </div>
    <div className={`${row.list} ${styles.colsIngredient}`}>
      <div className={row.head}><span>المشروب</span><span>التكلفة</span><span>سعر البيع</span><span /></div>
      {costs.data.map((d) => <Fragment key={d.productId}>
        <button type="button" className={`${row.row} ${styles.rowButton}`} onClick={() => setOpen(open === d.productId ? null : d.productId)} aria-expanded={open === d.productId}>
          <span className={row.name} title={d.name}>{d.name}</span>
          <span className={row.num}>{m(d.totalCost)}</span>
          <span className={`${row.num} ${styles.costLine}`}>{d.salePrice > 0 ? m(d.salePrice) : 'بانتظار التسعير'}</span>
          <span className={row.action} aria-hidden="true">{open === d.productId ? '▴' : '▾'}</span>
        </button>
        {open === d.productId && <div className={styles.detail}>
          <div className={`${row.list} ${styles.colsCostLine}`}>
            {d.lines.map((l) => <div key={l.ingredientId} className={row.row}>
              <span className={row.name} title={l.ingredientName}>{l.ingredientName}</span>
              <span className={row.num}>{l.quantity} {unitLabel[l.unit] ?? l.unit} × {m(l.unitCost)}</span>
              <span className={row.num}>{m(l.lineCost)}</span>
            </div>)}
            <div className={row.row}>
              <span className={row.name}><strong>الإجمالي</strong></span>
              <span />
              <span className={row.num}><strong>{m(d.totalCost)}</strong></span>
            </div>
          </div>
        </div>}
      </Fragment>)}
    </div>
  </section>
}
