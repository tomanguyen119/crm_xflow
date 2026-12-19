import { expect, test, type Page } from '@playwright/test';
import { readE2eData } from './e2e-data';

const email = process.env.E2E_EMAIL;
const password = process.env.E2E_PASSWORD;
// records created through the API by global-setup.ts for this run (null without admin credentials)
const data = readE2eData();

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

test.describe('staff', () => {
  test.skip(!email || !password || !data, 'set E2E_EMAIL and E2E_PASSWORD (administrator) so global-setup can create the test data');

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

  test('discovery campaign created for this run opens its dashboard', async ({ page }) => {
    test.skip(data!.campaignId == null, 'no SEARCH discovery source is configured');
    const errors: string[] = [];
    page.on('pageerror', (e) => errors.push(e.message));
    await login(page, email!, password!);
    await page.goto('/discovery/campaigns');
    await page.locator(`tbody a[href="/discovery/campaigns/${data!.campaignId}"]`).first().click();
    await expect(page).toHaveURL(new RegExp(`/discovery/campaigns/${data!.campaignId}$`));
    await expect(page.getByTestId('discovery-campaign-detail')).toBeVisible();
    await expect(page.getByTestId('campaign-kpis')).toBeVisible();
    await expect(page.locator('main [role="alert"]')).toHaveCount(0);
    expect(errors).toEqual([]);
  });

  test('project created for this run renders its Gantt chart', async ({ page }) => {
    await login(page, email!, password!);
    await page.goto('/projects');
    await page.getByText(data!.projectName).first().click();
    await expect(page).toHaveURL(new RegExp(`/projects/${data!.projectId}`));
    await page.getByRole('tab', { name: /gantt/i }).click();
    await expect(page.getByTestId('gantt')).toBeVisible();
    await expect(page.getByTestId('gantt').getByText('Khảo sát hiện trạng')).toBeVisible();
  });
});

test.describe('customer portal', () => {
  test.skip(!data, 'set E2E_EMAIL and E2E_PASSWORD so global-setup can create the portal account');
  test('customer lands on the portal dashboard and sees only their project', async ({ page }) => {
    await login(page, data!.portalEmail, data!.portalPassword);
    await expect(page).toHaveURL(/\/portal/);
    await expect(page.getByTestId('portal-dashboard')).toBeVisible();
    await page.goto('/portal/projects');
    await expect(page.getByText(data!.projectName)).toBeVisible();
  });
});
