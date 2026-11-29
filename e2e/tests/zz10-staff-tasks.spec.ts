import { expect, test } from '@playwright/test'
import { API, pw, staffPage, adminPage, settle } from './support/helpers'

// Real API, throwaway DB (CI only). The admin gives a job to a staff member; the staff member sees only their own job and
// marks it done; the admin sees it as done. Staff never reach alerts and cannot create or cancel tasks.
const H = { 'X-GHOST-Request': '1' }

test('admin creates a task, staff sees and completes it, admin sees it done', async ({ browser, request }) => {
  test.setTimeout(120_000)
  const tok = async (u: string) => (await (await request.post(`${API}/api/auth/login`, { data: { username: u, password: pw }, headers: H })).json()).accessToken as string
  const A = { Authorization: `Bearer ${await tok('e2e_admin')}` }
  const S = { Authorization: `Bearer ${await tok('e2e_staff')}` }
  const users = await (await request.get(`${API}/api/users?role=Staff&pageSize=100`, { headers: A })).json()
  const staff = (users.items as { id: string; userName: string }[]).find((u) => u.userName === 'e2e_staff')!
  const title = 'جرد الثلاجة ' + Date.now()

  // API rules
  expect((await request.post(`${API}/api/staff-tasks`, { headers: S, data: { staffUserId: staff.id, title: 'x' } })).status(), 'staff cannot create').toBe(403)
  expect((await request.post(`${API}/api/staff-tasks`, { headers: A, data: { staffUserId: staff.id, title: ' ' } })).status(), 'empty title').toBe(400)
  expect((await request.get(`${API}/api/alerts`, { headers: S })).status(), 'staff cannot read alerts').toBe(403)

  // UI: admin creates it from the tasks page
  const admin = await adminPage(browser)
  await admin.page.goto('/admin/tasks')
  await settle(admin.page)
  await admin.page.getByTestId('task-staff').selectOption(staff.id)
  await admin.page.getByTestId('task-title').fill(title)
  await admin.page.getByTestId('task-create').click()
  await expect(admin.page.getByTestId('task-rows')).toContainText(title)

  // staff sees the card with this task and completes it
  const st = await staffPage(browser)
  await expect(st.page.getByTestId('staff-tasks')).toContainText(title)
  const mine = await (await request.get(`${API}/api/staff-tasks`, { headers: S })).json()
  expect((mine as { title: string }[]).some((t) => t.title === title)).toBe(true)
  await st.page.getByTestId('staff-tasks').locator('li', { hasText: title }).getByTestId('task-done').click()
  // the card disappears when no task is left, so count the task rows instead of reading the card
  await expect(st.page.getByTestId('staff-tasks').locator('li', { hasText: title })).toHaveCount(0)

  // admin sees it as done
  await admin.page.reload()
  await settle(admin.page)
  await admin.page.getByRole('combobox').last().selectOption('Done')
  await expect(admin.page.getByTestId('task-rows').locator('tr', { hasText: title })).toContainText('تمت')

  // a closed task cannot be completed again
  const all = await (await request.get(`${API}/api/staff-tasks?status=Done`, { headers: A })).json()
  const id = (all as { id: string; title: string }[]).find((t) => t.title === title)!.id
  expect((await request.post(`${API}/api/staff-tasks/${id}/done`, { headers: S, data: {} })).status()).toBe(400)
  await admin.ctx.close(); await st.ctx.close()
})
