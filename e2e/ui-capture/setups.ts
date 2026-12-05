import { expect, type Page } from '@playwright/test'

// Deterministic seeds, one per captured route. Each one leaves the database in exactly the state the page is meant to
// be judged in, and touches nothing the page does not show. Fixed names, fixed amounts, fixed order - a BEFORE and an
// AFTER must differ only by the page's own code.
const PW = process.env.E2E_PASSWORD ?? ''

export type Setup = (page: Page) => Promise<void>

async function loginAdmin(page: Page) {
  await page.goto('/admin/login')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_admin')
  await page.getByPlaceholder('كلمة المرور').fill(PW)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForURL(/\/admin$/)
}

async function loginStaff(page: Page) {
  await page.goto('/')
  await page.getByPlaceholder('اسم المستخدم').fill('e2e_staff')
  await page.getByPlaceholder('كلمة المرور').fill(PW)
  await page.getByRole('button', { name: 'تسجيل الدخول' }).click()
  await page.waitForTimeout(1500)
}

async function devicesSection(page: Page) {
  await page.getByRole('button', { name: /الأجهزة والجلسات/ }).first().click()
  await page.waitForTimeout(1200)
}

async function openShift(page: Page) {
  await page.getByRole('button', { name: /شيفتي|شيفت/ }).first().click()
  await page.waitForTimeout(1000)
  const open = page.getByRole('button', { name: 'فتح الشيفت' })
  if (await open.count()) {
    await open.click()
    await expect(page.getByRole('heading', { name: 'إغلاق الشيفت' })).toBeVisible({ timeout: 15_000 })
  }
}

export const SETUPS: Record<string, Setup> = {
  // The staff shell, section الأجهزة والجلسات: three devices at fixed rates and one live session, so the card grid is
  // judged with real content and a running timer instead of an empty state.
  '/': async (page) => {
    await loginAdmin(page)
    const devices = [
      { name: 'جهاز 1', category: 'عادي', single: '30', multi: '40' },
      { name: 'جهاز 2', category: 'عادي', single: '30', multi: '40' },
      { name: 'جهاز 3', category: 'VIP', single: '50', multi: '60' },
    ]
    for (const d of devices) {
      await page.goto('/admin/devices')
      await page.getByRole('button', { name: 'إضافة جهاز', exact: true }).click()
      await page.getByLabel('اسم الجهاز').fill(d.name)
      await page.getByLabel('الفئة').fill(d.category)
      await page.getByLabel('سعر الساعة الفردية (ج.م)').first().fill(d.single)
      await page.getByLabel('سعر الساعة المتعددة (ج.م)').first().fill(d.multi)
      await page.getByRole('button', { name: 'إنشاء الجهاز' }).click()
      await expect(page.getByText(/تم إنشاء الجهاز/)).toBeVisible()
    }

    await loginStaff(page)
    await devicesSection(page)
    await openShift(page)
    await devicesSection(page)

    // one live session on جهاز 1, started through the dialog the staff actually uses
    await page.getByRole('button', { name: /جهاز 1/ }).first().click()
    await expect(page.getByRole('heading', { name: 'بدء جلسة جديدة' })).toBeVisible()
    await page.getByRole('button', { name: 'فردية' }).click()
    await page.getByRole('button', { name: /بدء الجلسة/ }).click()
    await page.waitForTimeout(1500)

    await page.goto('/')
    await page.waitForTimeout(1200)
  },
}
