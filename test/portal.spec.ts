import { test, expect, type Page } from '@playwright/test'

async function configure(page: Page, field: string, key: string) {
  await page.locator('.mock').click()
  await page.locator('select[name="' + field + '"]').selectOption(key)
  await page.getByText('설정 적용').click()
}
for (const file of ['./', 'EquipmentAI-Mock.html']) {
  test(
    'A01/A08/A12: navigation and keyboard return ' + file,
    async ({ page }) => {
      const external: string[] = []
      page.on('request', (req) => {
        if (!req.url().startsWith('http://127.0.0.1:4193/ai/'))
          external.push(req.url())
      })
      await page.goto(file)
      await expect(page.locator('tbody tr')).toHaveCount(6)
      await page.getByText('이용 조건 확인').click()
      await expect(
        page.getByText(/원격 접속은 지원하지 않습니다/),
      ).toBeVisible()
      await page.goBack()
      await page.getByText('전체 보기').click()
      await page.getByLabel('상태 필터').selectOption('check')
      await expect(page.locator('tbody tr')).toHaveCount(3)
      await page.getByLabel('서비스 검색').fill('rag')
      await expect(page.locator('tbody tr')).toHaveCount(1)
      await page.locator('#service-rag').press('Enter')
      await expect(page.getByText('0.3.0-rc.3')).toBeVisible()
      await page.goBack()
      await expect(page.locator('#service-rag')).toBeFocused()
      await expect(page.getByLabel('서비스 검색')).toHaveValue('rag')
      await page.reload()
      await expect(page.locator('tbody tr')).toHaveCount(1)
      expect(external).toEqual([])
    },
  )
}
test('A07/A09: operator, viewer and engineer', async ({ page }) => {
  await page.goto('control/services/hermes')
  await page.getByText('운영 로그').click()
  await expect(page.getByText(/대상 숨김/).first()).toBeVisible()
  await configure(page, 'role', 'viewer')
  await page.locator('#service-hermes').click()
  await expect(page.getByText('운영 로그')).toHaveCount(0)
  await configure(page, 'role', 'engineer')
  await expect(page.getByText('업무별 이용 상태')).toBeVisible()
  await expect(page.locator('table')).toHaveCount(0)
  await page.goto('control/services/hermes')
  await expect(
    page.getByText('운영 화면에 접근할 권한이 없습니다.'),
  ).toBeVisible()
  await expect(page.locator('table')).toHaveCount(0)
  await expect(page.getByText('운영 로그')).toHaveCount(0)
})
test('A09: unsupported, empty and filtered records', async ({ page }) => {
  await page.goto('control/services')
  for (const [id, word] of [
    ['cm', '지원하지 않는'],
    ['studio', '조회된 로그'],
  ]) {
    await page.locator('#service-' + id).click()
    await page.getByText('운영 로그').click()
    await expect(page.getByText(new RegExp(word))).toBeVisible()
    await page.getByText('이전 화면').click()
  }
  await page.getByLabel('서비스 검색').fill('NoSuchService')
  await page.getByText('필터 초기화').click()
  await expect(page.locator('tbody tr')).toHaveCount(6)
})
test('A10: mock failure, expiry and project switch', async ({ page }) => {
  await page.goto('./')
  await expect(page.locator('tbody tr')).toHaveCount(6)
  await configure(page, 'state', 'offline')
  await expect(page.getByRole('alert')).toContainText('이전 결과')
  await page.getByText('연결 복원').click()
  await configure(page, 'state', 'expired')
  await expect(page.locator('table')).toHaveCount(0)
  await page.getByText('다시 로그인').click()
  await page.getByLabel('프로젝트 선택').selectOption('lab')
  await expect(page.locator('tbody tr')).toHaveCount(2)
  await page.getByLabel('프로젝트 선택').selectOption('empty')
  await expect(page.getByText(/등록된 서비스가 없습니다/)).toBeVisible()
})
test('A12: mobile navigation', async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 740 })
  await page.goto('./')
  await page.getByLabel('메뉴 열기').click()
  await page.locator('nav').getByText('서비스 현황').click()
  await expect(page.locator('tbody tr')).toHaveCount(6)
  await page.locator('#service-cm').click()
  await expect(page.getByText('점검 이력')).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(
    360,
  )
})
