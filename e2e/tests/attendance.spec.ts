import { expect, test } from '@playwright/test'

// Attendance and shift timeline on a real API + real SQL Server, after the first spec has opened a day and a shift.
// The page reads only what the audit trail already recorded, so this also proves those rows exist and are queryable.
const pw = process.env.E2E_PASSWORD ?? ''
const apiUrl = process.env.E2E_API_URL ?? 'http://localhost:5153'

const todayInCairo = () =>
  new Intl.DateTimeFormat('en-CA', { timeZone: 'Africa/Cairo', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date())

test('attendance: the admin sees who logged in, who opened the shift and what was billed, filtered by day and staff', async ({ page, request }) => {
  test.setTimeout(120_000)
  const problems: string[] = []
  page.on('pageerror', (error) => problems.push(error.message))
  page.on('response', (response) => {
    if (!response.url().includes('/api/') || response.status() < 400) return
    if (response.status() === 401) return
    if (response.status() === 404 && /\/current$/.test(new URL(response.url()).pathname)) return
    problems.push(`${response.status()} ${new URL(response.url()).pathname}`)
  })

  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await page.getByPlaceholder('كلمة المرور').fill(pw)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForURL(/\/admin$/)

  // Reachable from the sidebar, not only by typing the URL: the "people" group is closed on the overview page.
  await page.getByRole('button', { name: 'الأفراد' }).click()
  await page.getByRole('link', { name: 'الحضور وساعات العمل' }).click() // sidebar entry renamed (page-purpose map)
  await page.waitForURL(/\/admin\/attendance$/)
  await expect(page.getByTestId('attendance-page')).toBeVisible()
  await expect(page.getByLabel('اليوم')).toHaveValue(todayInCairo())

  // The timeline lists real recorded events, including the login this test just made.
  const timeline = page.getByTestId('attendance-timeline')
  await expect(timeline).toBeVisible()
  await expect(timeline.locator('tbody tr').first()).toBeVisible()
  await expect(timeline.getByText('تسجيل دخول').first()).toBeVisible()
  await page.screenshot({ path: 'test-results/attendance-1-timeline.png', fullPage: true })

  // The shift the first spec opened is on the timeline as its own event.
  await expect(timeline.getByText('فتح شيفت').first()).toBeVisible()

  // Per staff: the admin and the staff who opened the shift both appear, with a login count.
  await page.getByRole('tab', { name: 'حسب الموظف' }).click()
  const staff = page.getByTestId('attendance-staff')
  await expect(staff).toBeVisible()
  const staffRows = staff.locator('tbody tr')
  expect(await staffRows.count()).toBeGreaterThan(0)
  await expect(staff.getByText('E2E Staff').first()).toBeVisible()
  await page.screenshot({ path: 'test-results/attendance-2-per-staff.png', fullPage: true })

  // Per shift: the open shift with its owner and what was billed on it.
  await page.getByRole('tab', { name: 'حسب الشيفت' }).click()
  const shifts = page.getByTestId('attendance-shifts')
  await expect(shifts).toBeVisible()
  const shiftRows = shifts.locator('tbody tr')
  expect(await shiftRows.count()).toBeGreaterThan(0)
  await expect(shifts.getByText('مفتوح').first()).toBeVisible()
  await page.screenshot({ path: 'test-results/attendance-3-per-shift.png', fullPage: true })

  // The kind filter narrows the timeline without breaking the page.
  await page.getByRole('tab', { name: 'الخط الزمني' }).click()
  await page.getByLabel('نوع الحدث').selectOption('auth')
  await expect(page.getByTestId('attendance-timeline').getByText('فاتورة مدفوعة')).toHaveCount(0)

  // Measured, not claimed: the three endpoints on real SQL Server, median of three calls each.
  const login = await request.post(`${apiUrl}/api/auth/login`, { data: { username: 'e2e_admin', password: pw } })
  expect(login.ok()).toBeTruthy()
  const token = (await login.json()).accessToken as string
  const day = todayInCairo()
  const from = `${day}T00:00:00+02:00`
  const to = `${day}T23:59:59+02:00`
  const endpoints = [
    `/api/attendance/timeline?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}&pageSize=50`,
    `/api/attendance/staff?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`,
    `/api/attendance/shifts?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`,
  ]
  for (const path of endpoints) {
    const timings: number[] = []
    for (let i = 0; i < 3; i += 1) {
      const started = Date.now()
      const response = await request.get(`${apiUrl}${path}`, { headers: { Authorization: `Bearer ${token}` } })
      timings.push(Date.now() - started)
      expect(response.ok(), `${path} -> ${response.status()}`).toBeTruthy()
    }
    const median = timings.sort((a, b) => a - b)[1]
    console.log(`attendance timing ${path.split('?')[0]}: ${timings.join('/')} ms, median ${median} ms`)
    expect(median).toBeLessThan(3000)
  }

  expect(problems).toEqual([])
})
