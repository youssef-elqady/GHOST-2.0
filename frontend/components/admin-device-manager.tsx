'use client'

import { categoryLabel } from '@/lib/labels'
import { Suspense, use, useState } from 'react'
import Link from 'next/link'
import { useForm } from 'react-hook-form'
import { zodResolver } from '@hookform/resolvers/zod'
import { z } from 'zod'
import { ArrowUpLeft, Check, Gamepad2, Pencil, Plus, RefreshCw, Save, Search, Trash2 } from 'lucide-react'
import { Alert } from '@/components/ui/alert'
import { useToast } from '@/components/toast'
import { ErrorDetails } from '@/components/error-details'
import { rawErrorDetails } from '@/lib/error-details'
import { Badge } from '@/components/ui/badge'
import { Empty } from '@/components/ui/empty'
import { clearDeviceQueryCache, getDeviceQuery } from '@/lib/device-query'
import { createDevice, renameDevice, setDeviceActive, updateDeviceRates, type ApiDevice, type RateInput } from '@/lib/ghost-api'
import { useConfirm } from '@/components/confirm-dialog'
import { Drawer, DrawerMore } from '@/components/drawer'
import { Button } from '@/components/ui/button'
import styles from '@/components/admin-row-list.module.css'

const validOptionalRate = z.string().trim().refine((value) => !value || (Number.isFinite(Number(value)) && Number(value) > 0), 'أدخل سعرًا موجبًا صالحًا.')
const deviceSchema = z.object({
  name: z.string().trim().min(1, 'أدخل اسم الجهاز.').max(100, 'الاسم طويل جدًا.'),
  category: z.string().trim().min(1, 'أدخل فئة الجهاز.').max(100, 'اسم الفئة طويل جدًا.'),
  Single: validOptionalRate,
  Multi: validOptionalRate,
  Movie: validOptionalRate,
}).refine((values) => Boolean(values.Single || values.Multi), { message: 'أدخل سعرًا واحدًا على الأقل؛ لا توجد أسعار افتراضية.', path: ['Single'] })
const ratesSchema = z.object({
  Single: z.string().trim().refine((value) => !value || (Number.isFinite(Number(value)) && Number(value) > 0), 'أدخل قيمة موجبة صالحة.'),
  Multi: z.string().trim().refine((value) => !value || (Number.isFinite(Number(value)) && Number(value) > 0), 'أدخل قيمة موجبة صالحة.'),
  Movie: z.string().trim().refine((value) => !value || (Number.isFinite(Number(value)) && Number(value) > 0), 'أدخل قيمة موجبة صالحة.'),
})
type DeviceFormValues = z.infer<typeof deviceSchema>
type DraftRates = z.infer<typeof ratesSchema>

function draftsFromDevices(devices: ApiDevice[]): Record<string, DraftRates> {
  return Object.fromEntries(devices.map((device) => [device.id, {
    Single: String(device.rates.find((rate) => rate.playType.toLowerCase() === 'single')?.hourlyRate ?? ''),
    Multi: String(device.rates.find((rate) => rate.playType.toLowerCase() === 'multi')?.hourlyRate ?? ''),
    Movie: String(device.rates.find((rate) => rate.playType.toLowerCase() === 'movie')?.hourlyRate ?? ''),
  }]))
}

function deviceStatusLabel(status: string, isActive: boolean) {
  if (!isActive) return 'غير نشط'
  return ({ Available: 'متاح', Running: 'قيد التشغيل', Paused: 'متوقف مؤقتًا', Reserved: 'محجوز', Maintenance: 'صيانة', Offline: 'غير متصل' } as Record<string, string>)[status] ?? status
}

function deviceStatusTone(status: string, isActive: boolean) {
  if (!isActive || status === 'Offline') return 'danger' as const
  if (status === 'Running') return 'success' as const
  if (status === 'Paused' || status === 'Reserved' || status === 'Maintenance') return 'warning' as const
  return status === 'Available' ? 'success' as const : 'warning' as const
}

const rateFormat = new Intl.NumberFormat('ar-EG-u-nu-latn', { maximumFractionDigits: 2 })
function rateOf(device: ApiDevice, playType: 'single' | 'multi' | 'movie') {
  return device.rates.find((rate) => rate.playType.toLowerCase() === playType)?.hourlyRate
}
/** Every configured rate in one cell, so checking a device's pricing no longer needs the drawer (audit D-02). */
function rateCell(device: ApiDevice) {
  return ([['فردي', 'single'], ['متعدد', 'multi'], ['فيلم', 'movie']] as const)
    .map(([label, playType]) => { const value = rateOf(device, playType); return `${label} ${value === undefined ? '—' : rateFormat.format(value)}` })
    .join(' · ')
}
/** The current rate, so an empty field still shows what is saved (audit D-06). */
function ratePlaceholder(device: ApiDevice, playType: 'single' | 'multi' | 'movie') {
  const value = rateOf(device, playType)
  return value === undefined ? 'غير محدد' : rateFormat.format(value)
}
/** Arabic plural forms for the counts the owner reads (audit D-04). */
function deviceCountLabel(count: number) {
  if (count === 0) return 'لا أجهزة'
  if (count === 1) return 'جهاز واحد'
  if (count === 2) return 'جهازان'
  return count <= 10 ? `${rateFormat.format(count)} أجهزة` : `${rateFormat.format(count)} جهازًا`
}

function DeviceManagerLoading() {
  return <div className="admin-loading-state" role="status">جارٍ تحميل الأجهزة…</div>
}

function DeviceManagerContent({ token, deviceId, revision, onRefresh, message, onMessage }: {
  token: string
  deviceId?: string
  revision: number
  onRefresh: () => void
  message: string
  onMessage: (message: string) => void
}) {
  const confirm = useConfirm()
  const result = use(getDeviceQuery(token, revision))
  const devices = result.status === 'ready' ? result.devices : []
  const [selectedId, setSelectedId] = useState<string | null>(deviceId ?? null)
  const [createOpen, setCreateOpen] = useState(false)
  const selected = devices.find((device) => device.id === selectedId)
  const [search, setSearch] = useState('')
  const query = search.trim().toLocaleLowerCase('ar')
  const visibleDevices = devices.filter((device) => {
    if (deviceId && device.id.toLowerCase() !== deviceId.toLowerCase()) return false
    return !query || `${device.id} ${device.name} ${device.category} ${device.status} ${deviceStatusLabel(device.status, device.isActive)}`.toLocaleLowerCase('ar').includes(query)
  })
  const groups = [...new Set(visibleDevices.map((device) => device.category))]
  const [saving, setSaving] = useState<string | null>(null)
  const [error, setError] = useState('')
  const [errorDetails, setErrorDetails] = useState<string | undefined>()
  const toast = useToast()
  const [ratesDraft, setRatesDraft] = useState<Record<string, DraftRates>>(() => result.status === 'ready' ? draftsFromDevices(result.devices) : {})
  const [nameDraft, setNameDraft] = useState<Record<string, string>>({})
  const form = useForm<DeviceFormValues>({ resolver: zodResolver(deviceSchema), defaultValues: { name: '', category: '', Single: '', Multi: '', Movie: '' } })

  async function create(values: DeviceFormValues) {
    setSaving('create')
    setError(''); setErrorDetails(undefined)
    onMessage('')
    try {
      const rates: RateInput[] = []
      if (values.Single) rates.push({ playType: 'Single', hourlyRate: Number(values.Single) })
      if (values.Multi) rates.push({ playType: 'Multi', hourlyRate: Number(values.Multi) })
      if (values.Movie) rates.push({ playType: 'Movie', hourlyRate: Number(values.Movie) })
      await createDevice(token, { name: values.name.trim(), category: values.category.trim(), rates })
      form.reset({ name: '', category: '', Single: '', Multi: '', Movie: '' })
      toast.success('تم إنشاء الجهاز وحفظ الأسعار التي أدخلتها.')
      onRefresh()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'تعذر إنشاء الجهاز.'); setErrorDetails(rawErrorDetails(reason))
    } finally {
      setSaving(null)
    }
  }

  async function saveRates(device: ApiDevice) {
    const draft = ratesDraft[device.id] ?? { Single: '', Multi: '', Movie: '' }
    const parsed = ratesSchema.safeParse(draft)
    if (!parsed.success) {
      setError(parsed.error.issues[0]?.message ?? 'أدخل أسعارًا موجبة وصالحة.')
      return
    }
    const rates: RateInput[] = []
    for (const playType of ['Single', 'Multi', 'Movie'] as const) {
      const value = parsed.data[playType]
      const existing = device.rates.find((rate) => rate.playType.toLowerCase() === playType.toLowerCase())
      if (!value) {
        if (existing) rates.push({ playType, hourlyRate: existing.hourlyRate })
        continue
      }
      rates.push({ playType, hourlyRate: Number(value) })
    }
    if (!rates.length) {
      setError('أدخل سعرًا واحدًا على الأقل. لن يتم استبدال الأسعار بقيم افتراضية.')
      return
    }
    if (!(await confirm({ title: 'حفظ الأسعار', message: `حفظ أسعار الساعة للجهاز «${device.name}»؟`, confirmLabel: 'حفظ' }))) return
    setSaving(device.id)
    setError(''); setErrorDetails(undefined)
    onMessage('')
    try {
      await updateDeviceRates(device.id, rates, token)
      toast.success(`تم حفظ أسعار «${device.name}» في النظام.`)
      onRefresh()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'تعذر حفظ الأسعار.'); setErrorDetails(rawErrorDetails(reason))
    } finally {
      setSaving(null)
    }
  }

  async function rename(device: ApiDevice) {
    const next = (nameDraft[device.id] ?? device.name).trim()
    if (!next || next === device.name) return
    if (!(await confirm({ title: 'تغيير اسم الجهاز', message: `تغيير اسم «${device.name}» إلى «${next}»؟`, confirmLabel: 'تغيير الاسم' }))) return
    setSaving(device.id)
    setError(''); setErrorDetails(undefined)
    onMessage('')
    try {
      await renameDevice(device.id, next, token)
      setNameDraft((current) => ({ ...current, [device.id]: next }))
      toast.success(`تم تغيير اسم الجهاز إلى «${next}».`)
      onRefresh()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'تعذر تغيير اسم الجهاز.'); setErrorDetails(rawErrorDetails(reason))
    } finally {
      setSaving(null)
    }
  }

  async function toggleActive(device: ApiDevice) {
    const next = !device.isActive
    if (!(await confirm({ title: next ? 'إرجاع الجهاز' : 'إيقاف الجهاز', message: next ? `إرجاع «${device.name}» إلى الكاشير؟` : `إيقاف «${device.name}»؟ سيختفي من الكاشير ولا تُفتح عليه جلسات جديدة.`, confirmLabel: next ? 'إرجاع' : 'إيقاف' }))) return
    setSaving(device.id)
    setError(''); setErrorDetails(undefined)
    onMessage('')
    try {
      await setDeviceActive(device.id, next, token)
      toast.success(next ? `تم إرجاع «${device.name}» إلى الكاشير.` : `تم إيقاف «${device.name}».`)
      onRefresh()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'تعذر تغيير حالة الجهاز.'); setErrorDetails(rawErrorDetails(reason))
    } finally {
      setSaving(null)
    }
  }

  const requestError = result.status === 'error' ? result.message : ''
  return <section className={`admin-device-manager ${styles.screen}`} aria-label="إدارة الأجهزة" data-testid="devices-manager">
    
    {(requestError || (error && !selected)) && <Alert variant="warning"><span><strong>تعذر إكمال العملية</strong><small>{error || requestError}</small>{error && <ErrorDetails text={errorDetails} />}</span><button className="admin-inline-action" onClick={onRefresh}>إعادة المحاولة</button></Alert>}
    {message && <Alert variant="success"><Check aria-hidden="true" /><span>{message}</span></Alert>}
    <div className={styles.toolbar}>
      <div className={styles.heading}><h2>{deviceId ? 'تفاصيل الجهاز' : 'الأجهزة المحفوظة'}</h2>{!deviceId && <span className={styles.count}>{deviceCountLabel(devices.length)}</span>}</div>
      <span className={styles.spacer} />
      {!deviceId && <label className={styles.search}><Search aria-hidden="true" /><span className="sr-only">البحث في الأجهزة</span><input value={search} onChange={(event) => setSearch(event.target.value)} placeholder="ابحث بالاسم أو الفئة أو الحالة" data-testid="devices-search" /></label>}
      <button className="admin-secondary-button" data-testid="devices-refresh" onClick={onRefresh}><RefreshCw aria-hidden="true" />تحديث</button>
      {!deviceId && <Button data-testid="devices-add-toggle" onClick={() => setCreateOpen((open) => !open)} aria-expanded={createOpen} leadingIcon={<Plus aria-hidden="true" />}>{createOpen ? 'إخفاء نموذج الإضافة' : 'إضافة جهاز'}</Button>}
    </div>
    {!deviceId && createOpen && <section className="admin-device-create"><div><h2>إضافة جهاز</h2><p>أدخل سعرًا واحدًا على الأقل.</p></div>
      <form className="admin-device-form" data-testid="devices-create-form" onSubmit={form.handleSubmit(create)}>
        <label>اسم الجهاز<input {...form.register('name')} data-testid="devices-create-name" aria-invalid={Boolean(form.formState.errors.name)} aria-describedby={form.formState.errors.name ? 'device-name-error' : undefined} placeholder="مثال: PS5 — 1" maxLength={100} />{form.formState.errors.name && <small id="device-name-error" role="alert">{form.formState.errors.name.message}</small>}</label>
        <label>الفئة<input {...form.register('category')} data-testid="devices-create-category" aria-invalid={Boolean(form.formState.errors.category)} aria-describedby={form.formState.errors.category ? 'device-category-error' : undefined} placeholder="Room" maxLength={100} />{form.formState.errors.category && <small id="device-category-error" role="alert">{form.formState.errors.category.message}</small>}</label>
        <label>سعر الساعة الفردية (ج.م)<input {...form.register('Single')} data-testid="devices-create-single" inputMode="decimal" type="number" step="any" min="0.01" aria-invalid={Boolean(form.formState.errors.Single)} aria-describedby={form.formState.errors.Single ? 'device-single-error' : undefined} placeholder="غير محدد" />{form.formState.errors.Single && <small id="device-single-error" role="alert">{form.formState.errors.Single.message}</small>}</label>
        <label>سعر الساعة المتعددة (ج.م)<input {...form.register('Multi')} data-testid="devices-create-multi" inputMode="decimal" type="number" step="any" min="0.01" aria-invalid={Boolean(form.formState.errors.Multi)} aria-describedby={form.formState.errors.Multi ? 'device-multi-error' : undefined} placeholder="غير محدد" />{form.formState.errors.Multi && <small id="device-multi-error" role="alert">{form.formState.errors.Multi.message}</small>}</label>
        <label>سعر ساعة الفيلم (ج.م)<input {...form.register('Movie')} data-testid="devices-create-movie" inputMode="decimal" type="number" step="any" min="0.01" placeholder="غير محدد" /></label>
        <button className="admin-primary-button" data-testid="devices-create-submit" type="submit" disabled={saving !== null || Boolean(requestError)}><Plus aria-hidden="true" />{saving === 'create' ? 'جارٍ الإنشاء…' : 'إنشاء الجهاز'}</button>
      </form>
    </section>}
    {deviceId && <Link className="admin-back-link" href="/admin/devices"><ArrowUpLeft aria-hidden="true" />العودة إلى الأجهزة</Link>}
    {requestError ? null : visibleDevices.length === 0 ? <Empty icon={<Gamepad2 aria-hidden="true" />} title={deviceId ? 'لم يتم العثور على الجهاز' : 'لا توجد أجهزة محفوظة'} description={deviceId ? 'تحقق من المعرف أو ارجع إلى قائمة الأجهزة.' : 'أضف جهازًا من النموذج أعلاه.'} /> : groups.map((category) => <section className={`admin-device-group ${styles.group}`} key={category}>
      <header className={styles.groupHeader}><div><Gamepad2 aria-hidden="true" /><h2>{categoryLabel(category) || 'بلا فئة'}</h2></div><span>{deviceCountLabel(visibleDevices.filter((device) => device.category === category).length)}</span></header>
      <div className={`admin-device-list ${styles.list}`}>
        <div className={styles.head}><span>الجهاز</span><span>الحالة</span><span>أسعار الساعة (ج.م)</span><span /></div>
        {visibleDevices.filter((device) => device.category === category).map((device) => {
        return <article className={`calm-device-row ${styles.row}`} key={device.id} data-testid="devices-row" data-device-name={device.name}>
          <strong className={styles.name} title={device.name}>{device.name}</strong>
          <span className={styles.statusCell}><Badge tone={deviceStatusTone(device.status, device.isActive)} dot>{deviceStatusLabel(device.status, device.isActive)}</Badge></span>
          <span className={styles.num}>{rateCell(device)}</span>
          <span className={styles.action}><Button variant="secondary" size="sm" data-testid="devices-row-details" onClick={() => setSelectedId(device.id)}>تفاصيل</Button></span>
        </article>
        })}
      </div>
    </section>)}
    {selected && (() => {
      const device = selected
      const draft = ratesDraft[device.id] ?? { Single: '', Multi: '', Movie: '' }
      return <Drawer title={device.name} onClose={() => setSelectedId(null)}>
        <Badge tone={deviceStatusTone(device.status, device.isActive)} dot>{deviceStatusLabel(device.status, device.isActive)}</Badge>
        {error && <div role="alert" className="calm-danger">{error}<ErrorDetails text={errorDetails} /></div>}
        <div className="calm-device-fields">
        <label>سعر الساعة الفردية (ج.م)<input inputMode="decimal" type="number" step="any" data-testid="device-rate-single" value={draft.Single} onChange={(event) => setRatesDraft((current) => ({ ...current, [device.id]: { ...draft, Single: event.target.value } }))} placeholder={ratePlaceholder(device, 'single')} /></label>
        <label>سعر الساعة المتعددة (ج.م)<input inputMode="decimal" type="number" step="any" data-testid="device-rate-multi" value={draft.Multi} onChange={(event) => setRatesDraft((current) => ({ ...current, [device.id]: { ...draft, Multi: event.target.value } }))} placeholder={ratePlaceholder(device, 'multi')} /></label>
        <label>سعر ساعة الفيلم (ج.م)<input inputMode="decimal" type="number" step="any" data-testid="device-rate-movie" value={draft.Movie} onChange={(event) => setRatesDraft((current) => ({ ...current, [device.id]: { ...draft, Movie: event.target.value } }))} placeholder={ratePlaceholder(device, 'movie')} /></label>
        <small className="admin-device-rate-note">اترك الحقل فارغًا للاحتفاظ بالسعر الحالي.</small>
        <Button data-testid="device-rate-save" onClick={() => void saveRates(device)} disabled={saving !== null || Boolean(requestError)} leadingIcon={<Save aria-hidden="true" />}>{saving === device.id ? 'جارٍ الحفظ…' : 'حفظ الأسعار'}</Button>
        </div>
        <div className="calm-device-fields">
          <label>اسم الجهاز<input data-testid="device-rename-input" value={nameDraft[device.id] ?? device.name} maxLength={100} onChange={(event) => setNameDraft((current) => ({ ...current, [device.id]: event.target.value }))} /></label>
          <Button variant="secondary" data-testid="device-rename-save" onClick={() => void rename(device)} disabled={saving !== null || Boolean(requestError) || (nameDraft[device.id] ?? device.name).trim() === device.name || (nameDraft[device.id] ?? device.name).trim() === ''} leadingIcon={<Pencil aria-hidden="true" />}>{saving === device.id ? 'جارٍ الحفظ…' : 'حفظ الاسم'}</Button>
        </div>
        <div className="calm-device-actions">
          <Button variant="secondary" data-testid="device-toggle-active" onClick={() => void toggleActive(device)} disabled={saving !== null || Boolean(requestError)}>{device.isActive ? 'إيقاف الجهاز' : 'إرجاع الجهاز للكاشير'}</Button>
        </div>
        <DrawerMore><p>الفئة: {categoryLabel(device.category)}</p><p>أسعار الساعة محفوظة لكل نوع جلسة، ولا تتغير إلا بعد تأكيد الحفظ.</p><p>الجهاز اللي عليه جلسة مفتوحة لا يمكن تغيير اسمه أو حذفه. الجهاز اللي عليه جلسات قديمة يتوقف بدل الحذف حتى تبقى التقارير صحيحة.</p></DrawerMore>
      </Drawer>
    })()}

  </section>
}

export function AdminDeviceManager({ token, deviceId }: { token: string; deviceId?: string }) {
  const [revision, setRevision] = useState(0)
  const [message, setMessage] = useState('')
  const refresh = () => {
    clearDeviceQueryCache()
    setRevision((value) => value + 1)
  }
  return <Suspense fallback={<DeviceManagerLoading />}><DeviceManagerContent key={revision} token={token} deviceId={deviceId} revision={revision} onRefresh={refresh} message={message} onMessage={setMessage} /></Suspense>
}
