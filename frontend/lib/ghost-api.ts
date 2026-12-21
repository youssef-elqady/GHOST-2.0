import { ServerMessageError } from './error-details.ts'
import { isDeadlineError, timeoutError, timeoutFor } from './request-timeout.ts'
import { translateServerMessage } from './server-messages.ts'
export type ApiDeviceRate = { id: string; playType: 'Single' | 'Multi' | string; hourlyRate: number }
export type ApiDevice = { id: string; name: string; category: string; status: string; isActive: boolean; rates: ApiDeviceRate[] }
export type RateInput = { playType: 'Single' | 'Multi' | 'Movie'; hourlyRate: number }
export type AuthenticatedUser = { id: string; username: string; fullName: string; roles: string[]; welcomeName?: string | null }
export type AuthResponse = { status: 'authenticated'; tokenType: 'Bearer'; accessToken: string; expiresAtUtc: string; user: AuthenticatedUser }
export type PasswordChangeRequired = { status: 'password_change_required'; tokenType: 'Bearer'; passwordChangeToken: string; expiresAtUtc: string }
const API_BASE_URL = (process.env.NEXT_PUBLIC_GHOST_API_BASE_URL ?? 'http://localhost:5153').replace(/\/$/, '')

// --- Session plumbing: the provider registers these so every call can refresh once on 401. ---
let currentToken: string | null = null
let onTokenRefreshed: ((auth: AuthResponse) => void) | null = null
export function configureApiAuth(handlers: { token: string | null; onRefreshed?: (auth: AuthResponse) => void }) {
  currentToken = handlers.token
  if (handlers.onRefreshed) onTokenRefreshed = handlers.onRefreshed
}

/** Admin screens (under /admin) and staff screens keep separate sign-in cookies. */
const portalHeader = (): Record<string, string> => (typeof window !== 'undefined' && (window.location?.pathname ?? '').startsWith('/admin') ? { 'X-GHOST-Portal': 'admin' } : {})
const NO_REFRESH_PATHS = ['/api/auth/login', '/api/auth/change-password', '/api/auth/refresh', '/api/auth/logout']
let refreshing: Promise<AuthResponse | null> | null = null

export class RefreshUnavailableError extends Error {
  ambiguous: boolean
  constructor(ambiguous = false) { super(ambiguous ? 'تعذر تأكيد تجديد الجلسة. سجّل الدخول مجددًا لاستعادة الاتصال بأمان.' : 'النظام غير متاح مؤقتًا. نحاول استعادة الاتصال دون إنهاء جلستك.'); this.ambiguous = ambiguous }
}
/**
 * A navigation aborts the requests the page still has in flight, and that abort arrives as the same kind of error as a lost
 * answer (reviewer round 5, 4 Dec 2026: the browser suite failed with "sign in again" shown after a plain navigation). The
 * page records that it is going away, so an abort at that moment is a teardown, not a lost rotation: it must not retry the
 * rotating token and must not latch the portal as uncertain, or the next page shows the banner for nothing.
 */
let pageUnloading = false
if (typeof window !== 'undefined' && typeof window.addEventListener === 'function') {
  window.addEventListener('pagehide', () => { pageUnloading = true })
  // A back/forward restore brings the page back to life (reviewer #1 round 9, 4 Dec 2026): without this reset every later
  // refresh would be treated as a teardown and the screen would never sign in again.
  window.addEventListener('pageshow', () => { pageUnloading = false })
}
// Only the pagehide flag counts. A hidden page is not a leaving page: a minimized kiosk or a background tab is hidden and
// must still be able to renew its session (reviewer #1 round 9, 4 Dec 2026).
const leaving = () => pageUnloading

const uncertainPortals = new Set<string>()
const refreshPortal = () => 'X-GHOST-Portal' in portalHeader() ? 'admin' : 'staff'
const uncertaintyKey = () => `ghost-refresh-uncertain-${refreshPortal()}`
function isUncertain() {
  try { return uncertainPortals.has(refreshPortal()) || (typeof localStorage !== 'undefined' && localStorage.getItem(uncertaintyKey()) === '1') } catch { return uncertainPortals.has(refreshPortal()) }
}
function markUncertain() {
  uncertainPortals.add(refreshPortal())
  try { if (typeof localStorage !== 'undefined') localStorage.setItem(uncertaintyKey(), '1') } catch { /* memory latch remains */ }
}
export function clearRefreshUncertainty() {
  uncertainPortals.delete(refreshPortal())
  try { if (typeof localStorage !== 'undefined') localStorage.removeItem(uncertaintyKey()) } catch { /* nothing to persist */ }
}

/** Retry only a read-only readiness probe. Never replay a possibly consumed rotating token. */
export function refreshAccessToken(): Promise<AuthResponse | null> {
  const run = async (): Promise<AuthResponse | null> => {
    if (isUncertain()) throw new RefreshUnavailableError(true)
    let ready = false
    for (const delay of [0, 500, 1500]) {
      if (delay) await new Promise((resolve) => setTimeout(resolve, delay))
      try {
        const r = await fetch(`${API_BASE_URL}/health/ready`, { cache: 'no-store', signal: AbortSignal.timeout(2500) })
        if (r.ok) { ready = true; break }
      } catch { /* read-only probe is safe to retry */ }
    }
    if (!ready) throw new RefreshUnavailableError()
    // A refresh that never got an answer says nothing about whether the server rotated the token. The reachable trigger
    // is this request's own 8 second AbortSignal.timeout, not a page navigation: a navigation tears the page's JavaScript
    // down and never arrives here as an error. Retrying once is the same first rotation when nothing landed, so it is
    // safe; a second failure is the point at which we genuinely cannot tell, and only then is it ambiguous.
    // One retry, never a chain: a rotating token is not something to replay in a loop.
    const postRefresh = () => fetch(`${API_BASE_URL}/api/auth/refresh`, {
      method: 'POST', credentials: 'include', cache: 'no-store', signal: AbortSignal.timeout(8000), headers: { Accept: 'application/json', 'X-GHOST-Request': '1', ...portalHeader() },
    })
    const noAnswer = (e: unknown) => e instanceof DOMException && (e.name === 'AbortError' || e.name === 'TimeoutError')
    let response: Response
    let retried = false
    try {
      response = await postRefresh()
    } catch (first) {
      // The page is going away: the abort is the navigation, so nothing was learned about the token. No retry, no latch.
      if (leaving()) throw new RefreshUnavailableError()
      if (!noAnswer(first)) { markUncertain(); throw new RefreshUnavailableError(true) }
      retried = true
      try { response = await postRefresh() } catch {
        if (leaving()) throw new RefreshUnavailableError()
        markUncertain(); throw new RefreshUnavailableError(true)
      }
    }
    if (leaving()) throw new RefreshUnavailableError()
    let body = await response.json().catch(() => null) as (AuthResponse & { error?: string }) | null
    if (response.status === 503 && body?.error === 'refresh_busy') {
      // The server's grace path lost its collapse race and revoked nothing: the cookie is still good and the family is
      // alive. Retry at once, with no backoff, because the grace window closes ten seconds after the winning
      // consumption and a slow retry would present a spent token and become a real sign-out. If the immediate retry is
      // busy as well, that is the point to treat the session as uncertain rather than sign anyone out.
      retried = true
      try { response = await postRefresh() } catch {
        if (leaving()) throw new RefreshUnavailableError()
        markUncertain(); throw new RefreshUnavailableError(true)
      }
      if (leaving()) throw new RefreshUnavailableError()
      body = await response.json().catch(() => null) as (AuthResponse & { error?: string }) | null
      if (response.status === 503 && body?.error === 'refresh_busy') { markUncertain(); throw new RefreshUnavailableError(true) }
    }
    if (response.status === 401 && body?.error === 'invalid_session') {
      // After a retry this answer may be our own doing: the first attempt could have rotated the token and lost the
      // answer, leaving the retry to present a token that was already spent. Ending the session here would sign a
      // cashier out for a navigation, so it stays ambiguous instead.
      if (retried) { markUncertain(); throw new RefreshUnavailableError(true) }
      clearRefreshUncertainty(); return null
    }
    if (response.ok && body?.status === 'authenticated' && body.accessToken) return body
    // Even a 5xx may follow a committed rotation. Do not assume the old cookie is reusable.
    markUncertain(); throw new RefreshUnavailableError(true)
  }
  const locks = typeof navigator !== 'undefined' ? (navigator as Navigator & { locks?: LockManager }).locks : undefined
  refreshing ??= (locks ? locks.request(`ghost-refresh-${refreshPortal()}`, run) : run()).catch((error: unknown) => {
    if (typeof window !== 'undefined' && typeof CustomEvent !== 'undefined') window.dispatchEvent(new CustomEvent('ghost-auth-unavailable', { detail: error }))
    throw error
  }).finally(() => { refreshing = null })
  return refreshing
}

/**
 * Signing out must not hang (reviewer #2, 4 Dec 2026): the call gets a deadline and the local session is cleared whether the
 * server answered, refused or never replied. A hung logout used to leave the admin apparently signed in with no feedback.
 */
export async function logoutRequest() {
  const signal = typeof AbortSignal !== 'undefined' && typeof AbortSignal.timeout === 'function' ? AbortSignal.timeout(5_000) : undefined
  try {
    await fetch(`${API_BASE_URL}/api/auth/logout`, { method: 'POST', credentials: 'include', cache: 'no-store', headers: { 'X-GHOST-Request': '1', ...portalHeader() }, ...(signal ? { signal } : {}) })
  } catch { /* offline or out of time: the local session is cleared anyway */ }
  finally { currentToken = null }
}

async function send(path: string, init: RequestInit | undefined, token?: string, readOnly = false): Promise<Response> {
  // Every call gets a deadline (reviewer #2, 4 Dec 2026): a screen must never wait forever for an answer.
  const deadline = timeoutFor(init, readOnly)
  const timeoutSignal = typeof AbortSignal !== 'undefined' && typeof AbortSignal.timeout === 'function' ? AbortSignal.timeout(deadline) : undefined
  try {
    return await fetch(`${API_BASE_URL}${path}`, {
      ...init,
      credentials: 'include',
      headers: { Accept: 'application/json', ...portalHeader(), ...(init?.body && !(init.body instanceof FormData) ? { 'Content-Type': 'application/json' } : {}), ...(token ? { Authorization: `Bearer ${token}` } : {}), ...init?.headers },
      cache: 'no-store',
      ...(init?.signal ?? timeoutSignal ? { signal: init?.signal ?? timeoutSignal } : {}),
    })
  } catch (reason) {
    // Out of time: a read says nothing changed, a write says the result is unknown and must not be sent again blind.
    if (isDeadlineError(reason)) throw timeoutError(init, readOnly)
    throw new Error('تعذر الاتصال بالنظام. تأكد أن النظام يعمل ثم حاول مرة أخرى.')
  }
}

export async function request<T>(path: string, init?: RequestInit, token?: string, onHeaders?: (h: Headers) => void, readOnly = false): Promise<T> {
  let response = await send(path, init, token ? (currentToken ?? token) : undefined, readOnly)
  if (response.status === 401 && token && !NO_REFRESH_PATHS.includes(path)) {
    const next = await refreshAccessToken()
    if (!next) {
      if (typeof window !== 'undefined') window.dispatchEvent(new Event('ghost-admin-session-expired'))
      throw Object.assign(new Error('انتهت صلاحية الجلسة. سجّل الدخول مجددًا.'), { status: 401 })
    }
    if (next) {
      currentToken = next.accessToken
      onTokenRefreshed?.(next)
      response = await send(path, init, next.accessToken, readOnly)
    }
  }
  if (!response.ok) {
    // Only an explicit invalid_session from refresh ends a session.
    if (response.status === 401 && token && !NO_REFRESH_PATHS.includes(path)) throw new RefreshUnavailableError()
    const payload = await response.json().catch(() => null) as { error?: string; title?: string; codes?: string[]; code?: string } | null
    const error = payload?.error ?? payload?.title
    const messages: Record<string, string> = {
      invalid_credentials: 'اسم المستخدم أو كلمة المرور غير صحيحة.', account_locked: 'تم إيقاف الحساب مؤقتًا بعد محاولات فاشلة.',
      authentication_unavailable: 'خدمة تسجيل الدخول غير متاحة حاليًا.', password_change_rejected: 'تعذر تغيير كلمة المرور. تحقق من المتطلبات وحاول مجددًا.',
      invalid_request: 'راجع الحقول المدخلة وحاول مرة أخرى.', username_taken: 'اسم المستخدم مستخدم بالفعل.', staff_user_not_found: 'حساب الموظف غير موجود.', user_not_found: 'الحساب غير موجود.', welcome_name_too_long: 'اسم الترحيب أطول من 60 حرفًا.', password_rejected: 'كلمة المرور لا تحقق المتطلبات.', password_or_user_rejected: 'تعذر إنشاء الحساب. تحقق من اسم المستخدم وكلمة المرور.',
    }
    const passwordCodes = payload?.codes?.map((code) => ({ PasswordTooShort: 'كلمة المرور أقصر من 8 أحرف.', PasswordRequiresDigit: 'أضف رقمًا واحدًا على الأقل.', PasswordRequiresLower: 'أضف حرفًا صغيرًا واحدًا على الأقل.', PasswordRequiresUpper: 'أضف حرفًا كبيرًا واحدًا على الأقل.', PasswordRequiresLetter: 'أضف حرفًا واحدًا على الأقل.', PasswordMismatch: 'كلمة المرور الحالية غير صحيحة.' }[code])).filter(Boolean)
    const known = (error && messages[error]) || passwordCodes?.join(' ') || translateServerMessage(error)
    const fallback = response.status === 404 ? 'غير موجود.' : response.status === 403 ? 'غير مسموح لك بهذا الإجراء.' : response.status >= 500 ? 'حدث خطأ في النظام. حاول مرة أخرى، وإن تكرر أبلغ المدير.' : 'تعذر إكمال الطلب.'
    if (!known && error) throw Object.assign(new ServerMessageError(fallback, error, response.status), { code: payload?.code })
    // The code travels with the error: the staff close screen decides from it whether to ask for a reason, never by reading copy.
    throw Object.assign(new Error(known || fallback), { status: response.status, code: payload?.code })
  }
  onHeaders?.(response.headers)
  if (response.status === 204) return undefined as T
  return response.json() as Promise<T>
}
/** Thin shared wrapper for area API modules (lib/api-<area>.ts) so token refresh and error copy stay in one place. */
export function apiRequest<T>(path: string, init?: RequestInit, token?: string, readOnly = false) { return request<T>(path, init, token, undefined, readOnly) }
export function login(username: string, password: string) { return request<AuthResponse | PasswordChangeRequired>('/api/auth/login', { method: 'POST', body: JSON.stringify({ username, password }) }) }
export function changePassword(token: string, currentPassword: string, newPassword: string) { return request<AuthResponse>('/api/auth/change-password', { method: 'POST', body: JSON.stringify({ currentPassword, newPassword }) }, token) }
export function getDiscountPolicy(token: string): Promise<{ staffDiscountAllowed: boolean; maxProductPercent: number; maxGamingPercent: number }> { return request('/api/sales/discount-policy', undefined, token) }
export function getDevices(token?: string): Promise<ApiDevice[]> { return request('/api/devices', undefined, token) }
export function seedDefaultDevices(token?: string): Promise<{ added: number; message: string }> { return request('/api/devices/seed-defaults', { method: 'POST' }, token) }
export function createDevice(token: string, payload: { name: string; category: string; rates: RateInput[] }) { return request<{ deviceId: string }>('/api/devices', { method: 'POST', body: JSON.stringify(payload) }, token) }
export function updateDeviceRates(id: string, rates: RateInput[], token?: string): Promise<ApiDevice> { return request(`/api/devices/${encodeURIComponent(id)}/rates`, { method: 'PUT', body: JSON.stringify({ rates }) }, token) }
export function renameDevice(id: string, name: string, token: string): Promise<ApiDevice> { return request(`/api/devices/${encodeURIComponent(id)}/name`, { method: 'PUT', body: JSON.stringify({ name }) }, token) }
export function setDeviceActive(id: string, active: boolean, token: string): Promise<ApiDevice> { return request(`/api/devices/${encodeURIComponent(id)}/${active ? 'activate' : 'deactivate'}`, { method: 'POST' }, token) }
export function deleteDevice(id: string, token: string): Promise<void> { return request(`/api/devices/${encodeURIComponent(id)}`, { method: 'DELETE' }, token) }

// ---- Operations: business day, shifts, sessions, sales (server decides money, stock and permissions) ----
export type PlayTypeName = 'Single' | 'Multi' | 'Movie'
export type ApiBusinessDay = { id: string; businessDate: string; openedAt: string }
export type ApiShift = { id: string; businessDayId: string; staffUserId: string; staffName: string | null; status: 'Open' | 'Closed' | string; openedAt: string; closedAt: string | null; /** Null for a staff read: the cashier never receives a money figure. */ openingCash: number | null; expectedCash: number | null; actualCash: number | null; cashDifference: number | null; closingReason: string | null }
export type ApiSessionSummary = { id: string; startShiftId: string; endShiftId: string | null; status: 'Active' | 'Completed' | 'Cancelled' | string; startedAt: string; cancelledAt: string | null; isVoided: boolean; currentDeviceId: string | null; segmentCount: number; isInvoiced?: boolean; needsReview?: boolean; timeLimitMinutes?: number | null; billableSeconds?: number | null; endedAt?: string | null; invoiceId?: string | null; invoiceNumber?: string | null; invoiceTotal?: number | null }
export type ApiPaged<T> = { items: T[]; page: number; pageSize: number; totalCount: number }
export type CheckoutInput = { shiftId: string; items?: { productId: string; quantity: number }[]; sessionId?: string; discount?: { type: string; value: number; reason?: string }; idempotencyKey: string; amountReceived?: number; customerName?: string; customerId?: string; specialPrice?: boolean; allowDebt?: boolean; carriedItemIds?: string[] }
export type ApiProduct = { packName?: string | null; packSize?: number | null; prepSteps?: string | null; id: string; name: string; barcode: string | null; sku: string | null; category: string; unit: string; salePrice: number; avgCost: number; stockQuantity: number; minStock: number; warningStock: number; status: string; stockLevel: string; trackStock: boolean; staffPrice: number | null; createdById?: string | null; createdAt?: string | null; isIngredient?: boolean }
export type ApiSale = { isSpecialPrice?: boolean; id: string; invoiceNumber: string; shiftId: string; createdById?: string; sessionId?: string | null; paidAt?: string | null; status: string; subtotal: number; discountAmount: number; total: number; paidTotal: number; debtAmount?: number; refundedAmount?: number; createdAt: string; items: { itemType: string; description: string; quantity: number; unitPrice: number; lineTotal: number }[] }
export type ApiSaleQuoteLine = { productId: string; name: string; quantity: number; unitPrice: number; lineTotal: number; trackStock: boolean; stockAvailable: number; stockSufficient: boolean }
/** Server-computed price preview (POST /api/sales/quote). The number the cashier sees before paying is the number checkout will charge. */
export type ApiSaleQuote = { lines: ApiSaleQuoteLine[]; sessionId: string | null; gamingAmount: number | null; subtotal: number; discountAmount: number; total: number; warnings: string[] }
const enc = encodeURIComponent
/** 404 means "none open"; callers treat it as null instead of an error. */
async function orNull<T>(call: Promise<T>): Promise<T | null> { try { return await call } catch (e) { if ((e as { status?: number })?.status === 404) return null; throw e } }
export function openBusinessDay(token: string, businessDate: string) { return request<{ businessDayId: string; businessDate: string }>('/api/business-days', { method: 'POST', body: JSON.stringify({ businessDate }) }, token) }
export function ensureBusinessDay(token: string) { return request<{ businessDayId: string }>('/api/business-days/ensure-open', { method: 'POST' }, token) }
export function getCurrentBusinessDay(token: string) { return orNull(request<ApiBusinessDay>('/api/business-days/current', undefined, token)) }
/** The venue's date on the one Cairo clock. Clients never compute the business date from their own clock or display time zone. */
export function getVenueToday(token: string) { return request<{ date: string }>('/api/business-days/venue-today', undefined, token) }
export function getCurrentShift(token: string) { return orNull(request<ApiShift>('/api/shifts/current', undefined, token)) }
/** The cash physically in the drawer now: the last close minus any owner collection since. Null when nothing has closed. */
export function getExpectedOpening(token: string) { return request<{ amount: number | null }>('/api/shifts/expected-opening', undefined, token) }
export function openShift(token: string, businessDayId: string, staffUserId: string, openingCash: number) { return request<{ shiftId: string }>(`/api/business-days/${enc(businessDayId)}/shifts`, { method: 'POST', body: JSON.stringify({ staffUserId, openingCash }) }, token) }
export function closeShift(token: string, businessDayId: string, shiftId: string, actualCash: number, closingReason?: string, deficitAsStaffDebt?: boolean) { return request<unknown>(`/api/business-days/${enc(businessDayId)}/shifts/${enc(shiftId)}/close`, { method: 'POST', body: JSON.stringify({ actualCash, closingReason, deficitAsStaffDebt: deficitAsStaffDebt === true }) }, token) }
export type ApiDrawerWithdrawal = { id: string; type: 'Withdrawal' | 'Expense' | string; category: string | null; reason: string | null; amount: number; createdAt: string }
/** What this staff member recorded against the open shift: advances and purchases. The server returns no balance. */
export function listMyWithdrawals(token: string, shiftId: string) { return request<ApiDrawerWithdrawal[]>(`/api/shifts/${enc(shiftId)}/cash/withdrawals`, undefined, token) }
/** Advance to the signed-in staff member (the server fixes the beneficiary to the caller). */
export function recordAdvance(token: string, shiftId: string, amount: number, reason: string, idempotencyKey: string) { return request<unknown>(`/api/shifts/${enc(shiftId)}/cash/withdrawals`, { method: 'POST', body: JSON.stringify({ amount, category: 1, reason, idempotencyKey }) }, token) }
/** Purchase for the venue paid from the drawer, with a note of what was bought. */
export function recordVenuePurchase(token: string, shiftId: string, amount: number, reason: string, idempotencyKey: string) { return request<unknown>(`/api/shifts/${enc(shiftId)}/cash/expenses`, { method: 'POST', body: JSON.stringify({ amount, category: 'مشتريات للمكان', reason, idempotencyKey }) }, token) }
export type ApiWithdrawalCategory = { id: string; name: string; isActive: boolean }
/** The labels the admin offers for money taken out of the drawer (كهربا، إيجار...). */
export function listWithdrawalCategories(token: string, includeInactive = false) { return request<ApiWithdrawalCategory[]>(`/api/withdrawal-categories${includeInactive ? '?includeInactive=true' : ''}`, undefined, token) }
export function createWithdrawalCategory(token: string, name: string) { return request<ApiWithdrawalCategory>('/api/withdrawal-categories', { method: 'POST', body: JSON.stringify({ name }) }, token) }
export function renameWithdrawalCategory(token: string, id: string, name: string) { return request<ApiWithdrawalCategory>(`/api/withdrawal-categories/${enc(id)}`, { method: 'PUT', body: JSON.stringify({ name }) }, token) }
export function setWithdrawalCategoryActive(token: string, id: string, active: boolean) { return request<ApiWithdrawalCategory>(`/api/withdrawal-categories/${enc(id)}/active?active=${active}`, { method: 'PUT' }, token) }
/** A withdrawal taken under one of the admin's labels. */
export function recordLabeledWithdrawal(token: string, shiftId: string, amount: number, categoryName: string, reason: string, idempotencyKey: string) { return request<unknown>(`/api/shifts/${enc(shiftId)}/cash/withdrawals`, { method: 'POST', body: JSON.stringify({ amount, category: 2, reason, idempotencyKey, categoryName }) }, token) }
export type ApiWithdrawalCategoryTotal = { category: string; count: number; total: number }
/** Money taken out of the drawer in a range, totalled per label. */
export function getWithdrawalsByCategory(token: string, from: string, to: string) { return request<ApiWithdrawalCategoryTotal[]>(`/api/reports/withdrawals-by-category?from=${enc(from)}&to=${enc(to)}`, undefined, token) }
export function listSessions(token: string, query: { status?: string; shiftId?: string; deviceId?: string; needsReview?: boolean; page?: number; pageSize?: number } = {}) {
  const qs = new URLSearchParams(Object.entries(query).filter(([, v]) => v !== undefined).map(([k, v]) => [k, String(v)])).toString()
  return request<ApiPaged<ApiSessionSummary>>(`/api/sessions${qs ? `?${qs}` : ''}`, undefined, token)
}
/** specialCustomerId: the special hourly rate is chosen when the session starts and never afterwards. */
export function startSession(token: string, shiftId: string, deviceId: string, playType: PlayTypeName, specialCustomerId?: string, timeLimitMinutes?: number | null) { return request<{ sessionId: string }>('/api/sessions', { method: 'POST', body: JSON.stringify({ shiftId, deviceId, playType, ...(specialCustomerId ? { specialCustomerId } : {}), ...(timeLimitMinutes ? { timeLimitMinutes } : {}) }) }, token) }
export function pauseSession(token: string, id: string) { return request<unknown>(`/api/sessions/${enc(id)}/pause`, { method: 'POST' }, token) }
export function resumeSession(token: string, id: string) { return request<unknown>(`/api/sessions/${enc(id)}/resume`, { method: 'POST' }, token) }
export function changePlayType(token: string, id: string, playType: PlayTypeName) { return request<unknown>(`/api/sessions/${enc(id)}/play-type`, { method: 'POST', body: JSON.stringify({ playType }) }, token) }
export function updateTimeLimit(token: string, id: string, body: { extraMinutes?: number; makeOpenEnded?: boolean }) { return request<{ timeLimitMinutes: number | null }>(`/api/sessions/${enc(id)}/time-limit`, { method: 'POST', body: JSON.stringify({ extraMinutes: body.extraMinutes ?? null, makeOpenEnded: body.makeOpenEnded ?? false }) }, token) }
export function transferSession(token: string, id: string, newDeviceId: string, playType: PlayTypeName) { return request<unknown>(`/api/sessions/${enc(id)}/transfer`, { method: 'POST', body: JSON.stringify({ newDeviceId, playType }) }, token) }
export function completeSession(token: string, id: string, endShiftId: string) { return request<unknown>(`/api/sessions/${enc(id)}/complete`, { method: 'POST', body: JSON.stringify({ endShiftId }) }, token) }
export type SessionCancelReason = 'ChangedMind' | 'WrongDevice' | 'MovedSeat' | 'OperatorError' | 'Other'
/** Free cancellation inside the session's first minutes (owner's ruling 3 Dec 22:35). The server enforces the window. */
export function cancelSession(token: string, id: string, endShiftId: string, reason: SessionCancelReason, details?: string) { return request<{ sessionId: string; status: string; isVoided: boolean; amount: number; billableSeconds: number }>(`/api/sessions/${enc(id)}/cancel`, { method: 'POST', body: JSON.stringify({ endShiftId, reason, details: details ?? null }) }, token) }
export type ApiSessionCancellation = { sessionId: string; deviceName: string | null; staffName: string | null; startedAt: string; cancelledAt: string; reason: string | null; isVoided: boolean; playedSeconds: number; amount: number; cancelledByName: string | null }
export function listSessionCancellations(token: string, query: { from?: string; to?: string } = {}) {
  const qs = new URLSearchParams(Object.entries(query).filter(([, v]) => v !== undefined && v !== '').map(([k, v]) => [k, String(v)])).toString()
  return request<ApiSessionCancellation[]>(`/api/reports/session-cancellations${qs ? `?${qs}` : ''}`, undefined, token)
}
/** idempotencyKey must be created once per checkout attempt and reused on retry so a double tap never double-charges. */
/** A quote writes nothing: it is a POST only because of its body, so a timeout is a plain retry (reviewer #2, 4 Dec 2026). */
export function quoteSale(token: string, input: { shiftId: string; items: { productId: string; quantity: number }[]; sessionId?: string; discount?: { type: string; value: number; reason: string }; specialPrice?: boolean; carriedItemIds?: string[] }) { return request<ApiSaleQuote>('/api/sales/quote', { method: 'POST', body: JSON.stringify(input) }, token, undefined, true) }
export function checkout(token: string, input: CheckoutInput) { return request<ApiSale>('/api/sales/checkout', { method: 'POST', body: JSON.stringify(input) }, token) }
export type ApiInvoicePrint = { sale: ApiSale; isCopy: boolean; label: string; gaming?: ApiSaleGaming | null }
/** Registers the print on the server (audited, first print is the original, later ones are copies). Staff can print only their own invoices. */
export function printInvoice(token: string, saleId: string) { return request<ApiInvoicePrint>(`/api/sales/${enc(saleId)}/print`, { method: 'POST' }, token) }
export type ApiGamingSegment = { deviceName: string; playType: string; hourlyRate: number; startedAt: string; endedAt: string | null; billableSeconds: number }
export type ApiSaleGaming = { sessionId: string; startedAt: string; endedAt: string | null; billableSeconds: number; segments: ApiGamingSegment[] }
export function newIdempotencyKey() { return globalThis.crypto.randomUUID() }
/** The staff card for one product: how it is made and what goes into a serving. No cost, no margin (the server strips them). */
export type ApiProductCardIngredient = { name: string; unit: string; quantity: number }
export type ApiProductCard = { productId: string; name: string; category: string; prepSteps: string | null; ingredients: ApiProductCardIngredient[] }
export function getProductCard(token: string, productId: string) { return request<ApiProductCard>(`/api/products/${enc(productId)}/card`, undefined, token) }
/**
 * The sellable list. `pos` asks for what the till shows: the priced products plus the ones still waiting for a price,
 * which the till draws greyed and untappable so staff can see the drink exists without selling it at a wrong price.
 */
export function getProducts(token: string, search?: string, pos?: boolean) {
  const q = new URLSearchParams(pos ? { pos: 'true' } : { status: 'Active' })
  if (search) q.set('search', search)
  return request<ApiProduct[]>(`/api/products?${q.toString()}`, undefined, token)
}
/** How the item arrives: "كرتونة" of 1000 ml. Both together, or both null to clear. */
export function setProductPack(token: string, id: string, packName: string | null, packSize: number | null) {
  return request<ApiProduct>(`/api/products/${enc(id)}/pack`, { method: 'PUT', body: JSON.stringify({ packName, packSize }) }, token)
}
export type ApiOutageItem = { sessionId: string; deviceId: string | null; deviceName: string | null; startedAt: string; outageStartedAt: string; outageEndedAt: string; amountIfEndedAtOutageStart: number; billableSecondsSoFar: number }
export type ApiOutageNotice = { sessionId: string; deviceName: string | null; startedAt: string; outageStartedAt: string; outageEndedAt: string; totalAmount: number; billableSeconds: number }
export function getOutageNotices(token: string) { return request<ApiOutageNotice[]>('/api/sessions/outage-review/notices', undefined, token) }
export function acknowledgeOutage(token: string, sessionId: string) { return request<void>(`/api/sessions/outage-review/${sessionId}/acknowledge`, { method: 'POST' }, token) }
export function getOutageReview(token: string) { return request<ApiOutageItem[]>('/api/sessions/outage-review', undefined, token) }
export function approveOutage(token: string, sessionId: string, endShiftId: string, actualEndAt: string, note?: string) { return request<{ sessionId: string; totalAmount: number; billableSeconds: number }>(`/api/sessions/outage-review/${enc(sessionId)}/approve`, { method: 'POST', body: JSON.stringify({ endShiftId, actualEndAt, note }) }, token) }
export type ApiStockMovement = { correctedQuantity?: number; id: string; type: string; qtyDelta: number; unitCost: number; balanceAfter: number; shiftId: string | null; userId: string; reason: string; createdAt: string }
export type ApiReceipt = { paymentTerms?: 'PaidInCash' | 'OnCredit' | string; id: string; shiftId: string; createdById: string; supplierName: string | null; invoiceReference: string | null; notes: string | null; status: string; totalCost: number; rejectionReason: string | null; createdAt: string; items: { productId: string; quantity: number; unitCost: number; lineTotal: number }[] }
export type IntakeReportRow = { userId: string; userName: string | null; productId: string; productName: string; operations: number; quantity: number; cost: number; isIngredient?: boolean }
export function createStockReceipt(token: string, input: { onCredit?: boolean; isOpening?: boolean; paymentTerms?: 'PaidInCash' | 'PaidFromTreasury' | 'OnCredit' | 'Opening'; shiftId: string; supplierName?: string; invoiceReference?: string; notes?: string; idempotencyKey: string; items: { productId: string; quantity: number; unitCost: number; packs?: number; packCost?: number; totalCost?: number }[] }) { return request<ApiReceipt>('/api/stock-receipts', { method: 'POST', body: JSON.stringify(input) }, token) }
export function listStockReceipts(token: string) { return request<ApiReceipt[]>('/api/stock-receipts', undefined, token) }
export function getProductMovements(token: string, productId: string, take = 30) { return request<ApiStockMovement[]>(`/api/products/${enc(productId)}/movements?take=${take}`, undefined, token) }
export function correctIntake(token: string, movementId: string, quantity: number, reason: string, shiftId?: string) { return request<unknown>(`/api/stock-intake/movements/${enc(movementId)}/correct`, { method: 'POST', body: JSON.stringify({ quantity, reason, shiftId }) }, token) }
export function getIntakeReport(token: string, rangeFrom: string, rangeTo: string) { return request<IntakeReportRow[]>(`/api/stock-intake/report?rangeFrom=${enc(rangeFrom)}&rangeTo=${enc(rangeTo)}`, undefined, token) }
export function listSales(token: string, query: { shiftId?: string; status?: string } = {}) {
  const p = new URLSearchParams(); if (query.shiftId) p.set('shiftId', query.shiftId); if (query.status) p.set('status', query.status)
  return request<ApiSale[]>(`/api/sales${p.size ? `?${p}` : ''}`, undefined, token)
}
/** One page of invoices plus the total count (admin list). */
export async function listSalesPage(token: string, query: { status?: string; search?: string; from?: string; to?: string; page: number; pageSize: number }): Promise<{ items: ApiSale[]; total: number }> {
  const p = new URLSearchParams({ page: String(query.page), pageSize: String(query.pageSize) }); if (query.status) p.set('status', query.status)
  if (query.search) p.set('search', query.search); if (query.from) p.set('from', query.from); if (query.to) p.set('to', query.to)
  let total = 0
  const items = await request<ApiSale[]>(`/api/sales?${p}`, undefined, token, (h) => { total = Number(h.get('X-Total-Count') ?? 0) })
  return { items, total: total || items.length }
}
export function refundSale(token: string, saleId: string, input: { reason: string; returnToStock: boolean }) { return request<ApiSale>(`/api/sales/${enc(saleId)}/refund`, { method: 'POST', body: JSON.stringify(input) }, token) }

export type ApiCashEntry = { id: string; type: string; direction: string; amount: number; category: string | null; reason: string | null; createdById: string; createdAt: string }
export type ApiCashSummary = { shiftId: string; status: string; openingCash: number; totalIn: number; totalOut: number; expectedCash: number; outByType: { type: string; amount: number }[]; entries: ApiCashEntry[] }
export function listShifts(token: string, query: { status?: string; staffUserId?: string; from?: string; to?: string; page?: number; pageSize?: number } = {}) {
  const qs = new URLSearchParams(Object.entries(query).filter(([, v]) => v !== undefined && v !== '').map(([k, v]) => [k, String(v)])).toString()
  return request<ApiPaged<ApiShift>>(`/api/shifts${qs ? `?${qs}` : ''}`, undefined, token)
}
export function getShift(token: string, id: string) { return request<ApiShift>(`/api/shifts/${enc(id)}`, undefined, token) }
export type ApiTreasuryCashIn = { id: string; purpose: number; amount: number; drawn: number; createdAt: string; remaining: number; signedRemaining: number }
export type ApiTreasuryPool = { poolTotal: number; openShiftId: string | null; openDrawerCash: number; uncollectedClosedShifts: { shiftId: string; actualCash: number; alreadyCollected: number; uncollected: number }[]; unspentCashIns?: ApiTreasuryCashIn[] }
export function getTreasuryPool(token: string) { return request<ApiTreasuryPool>('/api/treasury/pool', undefined, token) }
/** Money the Admin brings into the treasury with no shift open. The reason is from the owner's fixed list: 1 = a debt collected. */
export function recordTreasuryCashIn(token: string, amount: number, idempotencyKey: string) {
  return request<{ id: string; amount: number; purpose: string; signedAmount: number }>('/api/treasury/cash-in', { method: 'POST', body: JSON.stringify({ amount, purpose: 1, idempotencyKey }) }, token)
}
export function collectFromTreasury(token: string, amount: number, reason: string, idempotencyKey: string) { return request<{ drawId: string; amount: number; poolAfter: number }>('/api/treasury/collect', { method: 'POST', body: JSON.stringify({ amount, reason, idempotencyKey }) }, token) }
export function getShiftCash(token: string, id: string) { return request<ApiCashSummary>(`/api/shifts/${enc(id)}/cash`, undefined, token) }
export type ApiSegment = { id: string; deviceId: string; playType: string; appliedHourlyRate: number; startedAt: string; endedAt: string | null; pauses: { startedAt: string; endedAt: string | null; reason: string | null }[] }
export type ApiSessionDetail = { id: string; startShiftId: string; endShiftId: string | null; status: string; startedAt: string; cancelledAt: string | null; cancellationReason: string | null; isVoided: boolean; timeLimitMinutes?: number | null; cancelWindowSeconds?: number; segments: ApiSegment[] }
export function getSession(token: string, id: string) { return request<ApiSessionDetail>(`/api/sessions/${enc(id)}`, undefined, token) }
export function getSaleMovieAmount(token: string, id: string) { return request<{ amount: number }>(`/api/sales/${enc(id)}/movie-amount`, undefined, token) }
export function getSale(token: string, id: string) { return request<ApiSale>(`/api/sales/${enc(id)}`, undefined, token) }
export type ApiAuditLog = { id: string; userId: string | null; userName: string | null; actorType: string; action: string; entityType: string; entityId: string | null; oldValues: string | null; newValues: string | null; at: string }
export function listAuditLogs(token: string, query: { action?: string; entityType?: string; from?: string; to?: string; page?: number; pageSize?: number } = {}) {
  const qs = new URLSearchParams(Object.entries(query).filter(([, v]) => v !== undefined && v !== '').map(([k, v]) => [k, String(v)])).toString()
  return request<ApiPaged<ApiAuditLog>>(`/api/audit-logs${qs ? `?${qs}` : ''}`, undefined, token)
}
export type ApiUser = { id: string; userName: string; fullName: string; email: string | null; role: string | null; isActive: boolean; mustChangePassword: boolean; createdAt: string; welcomeName?: string | null }
export function listUsers(token: string, query: { role?: string; isActive?: boolean; page?: number; pageSize?: number } = {}) {
  const qs = new URLSearchParams(Object.entries(query).filter(([, v]) => v !== undefined && v !== '').map(([k, v]) => [k, String(v)])).toString()
  return request<ApiPaged<ApiUser>>(`/api/users${qs ? `?${qs}` : ''}`, undefined, token)
}
export function setWelcomeName(token: string, id: string, welcomeName: string) { return request<void>(`/api/users/${enc(id)}/welcome-name`, { method: 'PUT', body: JSON.stringify({ welcomeName }) }, token) }
export function createStaffUser(token: string, input: { userName: string; fullName: string; initialPassword: string; welcomeName?: string }) { return request<{ id: string }>('/api/users/staff', { method: 'POST', body: JSON.stringify(input) }, token) }
export function resetStaffPassword(token: string, id: string, newPassword: string) { return request<void>(`/api/users/${enc(id)}/reset-password`, { method: 'POST', body: JSON.stringify({ newPassword }) }, token) }
export function setStaffActive(token: string, id: string, active: boolean) { return request<void>(`/api/users/${enc(id)}/${active ? 'activate' : 'deactivate'}`, { method: 'POST' }, token) }
export function listAllProducts(token: string, search?: string, receivable?: boolean, includeIngredients?: boolean) {
  const q = new URLSearchParams()
  if (search) q.set('search', search)
  if (receivable) q.set('receivable', 'true')
  // Ingredients are their own module (owner, 3 Dec 23:57): only the intake screen asks for them.
  if (includeIngredients) q.set('includeIngredients', 'true')
  const s = q.toString()
  return request<ApiProduct[]>(`/api/products${s ? `?${s}` : ''}`, undefined, token)
}
export function createProduct(token: string, input: { name: string; barcode?: string; category: string; unit: string; salePrice?: number; minStock?: number; trackStock: boolean }) { return request<ApiProduct>('/api/products', { method: 'POST', body: JSON.stringify(input) }, token) }
export function setProductPrice(token: string, id: string, price: number, reason?: string) { return request<unknown>(`/api/products/${enc(id)}/price`, { method: 'PUT', body: JSON.stringify({ price, reason }) }, token) }
/** Owner, 6 Dec 2026: the low-stock threshold per product (10 by default); "قليل في المخزون" fires below it. */
export function setProductStockThreshold(token: string, id: string, minStock: number) { return request<ApiProduct>(`/api/products/${enc(id)}/stock-threshold`, { method: 'POST', body: JSON.stringify({ minStock }) }, token) }
export function setProductStaffPrice(token: string, id: string, staffPrice: number | null) { return request<unknown>(`/api/products/${enc(id)}/staff-price`, { method: 'PUT', body: JSON.stringify({ staffPrice }) }, token) }
/** Deletes a product only when it was never sold, has no stock history and no recipe uses it. */
export function deleteProduct(token: string, id: string) { return request<unknown>(`/api/products/${enc(id)}`, { method: 'DELETE' }, token) }
export function setProductEnabled(token: string, id: string, enabled: boolean) { return request<unknown>(`/api/products/${enc(id)}/${enabled ? 'enable' : 'disable'}`, { method: 'POST' }, token) }
/** Starts or stops counting the product's own stock row (owner, 6 Dec 2026: a ready product deducts one unit per sale). */
export function setProductTrackStock(token: string, id: string, track: boolean) { return request<unknown>(`/api/products/${enc(id)}/track-stock`, { method: 'POST', body: JSON.stringify({ track }) }, token) }
export function setProductPrepSteps(token: string, id: string, prepSteps: string | null) { return request<unknown>(`/api/products/${enc(id)}/prep-steps`, { method: 'PUT', body: JSON.stringify({ prepSteps }) }, token) }
export function approveReceipt(token: string, id: string) { return request<ApiReceipt>(`/api/stock-receipts/${enc(id)}/approve`, { method: 'POST' }, token) }
export type ReceiptRejectionOutcomeName = 'ReverseCash' | 'ChargeToStaff'
export function rejectReceipt(token: string, id: string, input: { reason: string; outcome: ReceiptRejectionOutcomeName; cashReturnShiftId?: string }) { return request<ApiReceipt>(`/api/stock-receipts/${enc(id)}/reject`, { method: 'POST', body: JSON.stringify(input) }, token) }
export type ApiDashboard = { from: string; to: string; invoiceCount: number; grossRevenue: number; gamingRevenue: number; productRevenue: number; discounts: number; refunds: number; netRevenue: number; productCost: number; productProfit: number; expenses: number; withdrawals: number; stockPurchases: number; gamingHours: number; activeSessions: number; pendingReceipts: number; pendingPricingProducts: number; topProducts: { productId: string; name: string; quantity: number; revenue: number; profit: number }[]; lowStock: { productId: string; name: string; stockQuantity: number; minStock: number; level: string }[] }
export type ApiDailyRow = { date: string; invoices: number; revenue: number; gamingRevenue: number; productRevenue: number; discounts: number; refunds: number; netRevenue: number }
export type ApiShiftReportRow = { shiftId: string; staffUserId: string; staffName: string; openedAt: string; closedAt: string | null; status: string; openingCash: number; salesCash: number; expenses: number; withdrawals: number; stockPurchases: number; refunds: number; expectedCash: number; actualCash: number | null; difference: number | null; supplierPayments?: number; debtPayments?: number; ownerCollections?: number; drawnAfterClose?: number }
export type ApiEmployeeReportRow = { staffUserId: string; staffName: string; shifts: number; invoices: number; revenue: number; refunds: number; netRevenue: number; expenses: number; withdrawals: number; cashDifferences: number }
export type ApiDeviceReportRow = { deviceId: string; name: string; category: string; sessions: number; hours: number; revenue: number }
const range = (from: string, to: string) => `from=${enc(from)}&to=${enc(to)}`
export function getDashboard(token: string, from: string, to: string) { return request<ApiDashboard>(`/api/reports/dashboard?${range(from, to)}`, undefined, token) }
export function getDailyReport(token: string, from: string, to: string) { return request<ApiDailyRow[]>(`/api/reports/daily?${range(from, to)}`, undefined, token) }
export function getShiftReport(token: string, from: string, to: string) { return request<ApiShiftReportRow[]>(`/api/reports/shifts?${range(from, to)}`, undefined, token) }
export function getEmployeeReport(token: string, from: string, to: string) { return request<ApiEmployeeReportRow[]>(`/api/reports/employees?${range(from, to)}`, undefined, token) }
export function getDeviceReport(token: string, from: string, to: string) { return request<ApiDeviceReportRow[]>(`/api/reports/devices?${range(from, to)}`, undefined, token) }
export type ApiSetting = { key: string; description: string; value: number; default: number; min: number; max: number; isDefault: boolean; updatedAt: string | null }
export function listSettings(token: string) { return request<ApiSetting[]>('/api/settings', undefined, token) }
export function updateSetting(token: string, key: string, value: string) { return request<ApiSetting>(`/api/settings/${key.split('/').map(enc).join('/')}`, { method: 'PUT', body: JSON.stringify({ value }) }, token) }
export type ApiBackup = { id: string; type: string; status: string; filePath: string | null; sizeBytes: number | null; error: string | null; createdAt: string; verifiedAt: string | null; prunedAt: string | null; externalCopy: string | null; backupDurationMs: number | null; verifyDurationMs: number | null }
export type ApiRestoreRehearsal = { backupId: string; backupPath: string; targetDatabase: string; restoreMilliseconds: number; migrationCount: number; latestMigration: string | null; productRows: number; schemaMatchesLive: boolean; completedAt: string }
export function listBackups(token: string) { return request<ApiBackup[]>('/api/backups', undefined, token) }
export function runBackup(token: string) { return request<ApiBackup>('/api/backups', { method: 'POST' }, token) }
/** Restores the newest verified backup into a throwaway database, proves it, and drops it. The venue database is only read. */
export function rehearseRestore(token: string, backupId?: string) { return request<ApiRestoreRehearsal>(`/api/backups/rehearsal${backupId ? `?backupId=${encodeURIComponent(backupId)}` : ''}`, { method: 'POST' }, token) }
export type ApiAlert = { type: string; severity: string; occurredAt: string; entityType: string; entityId: string; staffUserId: string | null; staffName: string | null; amount: number; threshold: number; detail: string | null }
export function listAlerts(token: string) { return request<ApiAlert[]>('/api/alerts', undefined, token) }

export type ApiSessionItem = { id: string; productId: string; productName: string; quantity: number; unitPrice: number; lineTotal: number; addedAt: string }
export function listSessionItems(token: string, sessionId: string) { return request<ApiSessionItem[]>(`/api/sessions/${enc(sessionId)}/items`, undefined, token) }
export function addSessionItem(token: string, sessionId: string, productId: string, quantity: number) { return request<ApiSessionItem>(`/api/sessions/${enc(sessionId)}/items`, { method: 'POST', body: JSON.stringify({ productId, quantity }) }, token) }
export function removeSessionItem(token: string, sessionId: string, itemId: string) { return request<unknown>(`/api/sessions/${enc(sessionId)}/items/${enc(itemId)}`, { method: 'DELETE' }, token) }

/**
 * The drinks a cancelled session kept (owner, 6 Dec 2026). A cancellation frees the device and keeps its record, and the
 * drinks stay on the till - without a session - so they can still be charged and only then leave stock.
 */
export type ApiCarriedDrink = { itemId: string; sessionId: string; deviceId?: string | null; productId: string; productName: string; quantity: number; unitPrice: number; lineTotal: number; addedAt: string; sessionStartedAt: string; isSellable: boolean }
export function listCarriedDrinks(token: string) { return request<ApiCarriedDrink[]>('/api/sessions/carried', undefined, token) }

export type ApiProductImage = { productId: string; version: number }
export function listProductImages(token: string) { return request<ApiProductImage[]>('/api/products/images', undefined, token) }
export async function fetchProductImage(token: string, productId: string): Promise<Blob | null> {
  const response = await send(`/api/products/${enc(productId)}/image`, { headers: { Accept: 'image/*' } }, currentToken ?? token)
  return response.ok ? response.blob() : null
}
export function uploadProductImage(token: string, productId: string, file: File) {
  const form = new FormData(); form.append('file', file)
  return request<unknown>(`/api/products/${enc(productId)}/image`, { method: 'PUT', body: form }, token)
}
export function deleteProductImage(token: string, productId: string) { return request<unknown>(`/api/products/${enc(productId)}/image`, { method: 'DELETE' }, token) }
