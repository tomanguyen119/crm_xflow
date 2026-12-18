import { expect, test, type Page } from '@playwright/test';

const email = process.env.E2E_EMAIL;
const password = process.env.E2E_PASSWORD;
const portalEmail = process.env.E2E_PORTAL_EMAIL;
const portalPassword = process.env.E2E_PORTAL_PASSWORD;

async function login(page: Page, user: string, pass: string) {
  await page.goto('/login');
  await page.getByTestId('login-form').waitFor();
  await page.locator('#email').fill(user);
  await page.locator('#password').fill(pass);
  await page.locator('[data-testid="login-form"] button[type="submit"]').click();
  // wait until the session is established before navigating elsewhere (navigating earlier aborts the login request)
  await page.waitForURL((url) => !url.pathname.startsWith('/login'), { timeout: 20_000 });
}

test('login page renders', async ({ page }) => {
  await page.goto('/login');
  await expect(page.getByTestId('login-form')).toBeVisible();
  await expect(page.locator('#email')).toBeVisible();
});

test.describe('staff (live backend)', () => {
  test.skip(!email || !password, 'set E2E_EMAIL and E2E_PASSWORD');

  test('login and visit the main screens without errors', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (e) => errors.push(e.message));
    await login(page, email!, password!);
    await expect(page).not.toHaveURL(/\/login/);
    const paths = ['/', '/leads', '/customers', '/opportunities', '/tasks', '/products', '/quotations', '/contracts', '/payments', '/payments/refunds', '/receivables',
      '/projects', '/tickets', '/sla-policies', '/kb', '/automation/workflows', '/reports', '/system/users', '/system/roles', '/system/audit-logs', '/profile',
      '/marketing/campaigns', '/marketing/segments', '/marketing/tags', '/dashboard/marketing', '/discovery/campaigns', '/ai', '/ai/actions', '/ai/insights', '/ai/settings',
      '/automation/workflows/new', '/system/holidays', '/discovery/results', '/messaging/providers', '/dashboard/sales'];
    for (const p of paths) {
      await page.goto(p);
      await expect(page.locator('main')).toBeVisible();
      await expect(page.locator('main [role="alert"]')).toHaveCount(0, { timeout: 15_000 });
    }
    expect(errors).toEqual([]);
  });

  test('opportunity kanban shows the 12 pipeline columns', async ({ page }) => {
    await login(page, email!, password!);
    await page.goto('/opportunities');
    await expect(page.getByTestId('kanban-column')).toHaveCount(12);
  });

  test('first discovery campaign opens its dashboard', async ({ page }) => {
    const errors: string[] = [];
    page.on('pageerror', (e) => errors.push(e.message));
    await login(page, email!, password!);
    await page.goto('/discovery/campaigns');
    await expect(page.locator('main')).toBeVisible();
    await page.waitForLoadState('networkidle');
    const first = page.locator('tbody a[href^="/discovery/campaigns/"]').first();
    test.skip((await first.count()) === 0, 'no discovery campaign available');
    await first.click();
    await expect(page).toHaveURL(/\/discovery\/campaigns\/\d+/);
    await expect(page.getByTestId('discovery-campaign-detail')).toBeVisible();
    await expect(page.getByTestId('campaign-kpis')).toBeVisible();
    await expect(page.locator('main [role="alert"]')).toHaveCount(0);
    expect(errors).toEqual([]);
  });

  test('first project renders its Gantt chart', async ({ page }) => {
    await login(page, email!, password!);
    await page.goto('/projects');
    await page.locator('tbody tr').first().click();
    test.skip(!/\/projects\/\d+/.test(page.url()), 'no project available');
    await page.getByRole('tab', { name: /gantt/i }).click();
    await expect(page.getByTestId('gantt').or(page.getByText(/Gantt|công việc có ngày/i))).toBeVisible();
  });
});

test.describe('customer portal (live backend)', () => {
  test.skip(!portalEmail || !portalPassword, 'set E2E_PORTAL_EMAIL and E2E_PORTAL_PASSWORD');
  test('customer lands on the portal dashboard', async ({ page }) => {
    await login(page, portalEmail!, portalPassword!);
    await expect(page).toHaveURL(/\/portal/);
    await expect(page.getByTestId('portal-dashboard')).toBeVisible();
  });
});
