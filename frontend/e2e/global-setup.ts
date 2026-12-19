import { request, type APIRequestContext, type FullConfig } from '@playwright/test';
import { mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { dirname } from 'node:path';
import { E2E_DATA_FILE, type E2eData } from './e2e-data';

/**
 * Creates the records the E2E tests need through the real API (no SQL, no fixtures in the database):
 * a customer, a deployment project with dated tasks (Gantt), a customer-portal account for that customer and a
 * lead-discovery campaign. Every run uses a unique suffix, so the tests never depend on data that already exists.
 * Needs E2E_EMAIL / E2E_PASSWORD of an administrator (in CI: the bootstrap admin created by the API on first start).
 */
export default async function globalSetup(config: FullConfig) {
  rmSync(E2E_DATA_FILE, { force: true });
  const email = process.env.E2E_EMAIL;
  const password = process.env.E2E_PASSWORD;
  if (!email || !password) return; // staff/portal suites skip themselves
  const baseURL = process.env.E2E_API_URL ?? config.projects[0]?.use.baseURL ?? 'http://localhost:5173';

  const anon = await request.newContext({ baseURL });
  const login = await anon.post('/api/v1/auth/login', { data: { email, password } });
  if (!login.ok()) throw new Error(`E2E admin login failed (${login.status()}): ${await login.text()}`);
  const { accessToken, user } = (await login.json()) as { accessToken: string; user: { id: number } };
  await anon.dispose();

  const api = await request.newContext({ baseURL, extraHTTPHeaders: { Authorization: `Bearer ${accessToken}` } });
  try {
    const run = `${Date.now().toString(36)}${Math.floor(Math.random() * 1e4).toString(36)}`;
    const today = new Date();
    const day = (offset: number) => new Date(today.getTime() + offset * 86_400_000).toISOString().slice(0, 10);

    const customer = await post<{ id: number }>(api, '/api/v1/customers', {
      name: `Công ty E2E ${run}`, phone: `09${String(Date.now()).slice(-8)}`,
      email: `lienhe-${run}@e2e.example`, province: 'Hà Nội', country: 'VN', status: 'ACTIVE',
    });

    const { project } = await post<{ project: { id: number; name: string } }>(api, '/api/v1/projects', {
      name: `Triển khai HrOnline E2E ${run}`, customerId: customer.id, productLine: 'HRONLINE', startDate: day(0), projectManagerId: user.id,
    });
    const task = (title: string, start: number, due: number) => ({
      title, startDate: day(start), dueDate: day(due), priority: 'MEDIUM', isMilestone: false, isCustomerVisible: true, requiresCustomerApproval: false,
    });
    await post(api, `/api/v1/projects/${project.id}/tasks`, task('Khảo sát hiện trạng', 0, 5));
    await post(api, `/api/v1/projects/${project.id}/tasks`, task('Cấu hình hệ thống', 6, 15));

    const portalEmail = `portal-${run}@e2e.example`;
    const portalPassword = `E2e-Portal-${run}!9`;
    await post(api, '/api/v1/users', {
      email: portalEmail, fullName: `Khách hàng E2E ${run}`, password: portalPassword, userType: 'CUSTOMER', customerId: customer.id,
      preferredLanguage: 'vi', roleCodes: ['CUSTOMER_ADMIN'],
    });

    const sources = await get<{ code: string; role: string }[]>(api, '/api/v1/discovery/sources');
    const search = sources.find((s) => s.role === 'SEARCH');
    let campaignId: number | null = null;
    if (search) {
      const campaign = await post<{ id: number }>(api, '/api/v1/discovery/campaigns', {
        name: `Chiến dịch E2E ${run}`, productLine: 'HRONLINE', sourceCodes: [search.code], keywords: ['công ty may mặc'], provinces: ['Bắc Ninh'],
        targetCount: 50, dailyLimit: 20, scheduleType: 'MANUAL', requireReview: true,
      });
      campaignId = campaign.id;
    }

    const data: E2eData = {
      run, customerId: customer.id, projectId: project.id, projectName: project.name, portalEmail, portalPassword, campaignId,
    };
    mkdirSync(dirname(E2E_DATA_FILE), { recursive: true });
    writeFileSync(E2E_DATA_FILE, JSON.stringify(data, null, 2));
  } finally {
    await api.dispose();
  }
}

async function post<T = unknown>(api: APIRequestContext, url: string, data: unknown): Promise<T> {
  const res = await api.post(url, { data });
  if (!res.ok()) throw new Error(`POST ${url} failed (${res.status()}): ${await res.text()}`);
  return (res.status() === 204 ? {} : await res.json()) as T;
}

async function get<T>(api: APIRequestContext, url: string): Promise<T> {
  const res = await api.get(url);
  if (!res.ok()) throw new Error(`GET ${url} failed (${res.status()}): ${await res.text()}`);
  return (await res.json()) as T;
}
