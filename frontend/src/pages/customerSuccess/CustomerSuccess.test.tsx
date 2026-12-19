// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import { menu, visibleMenuGroups } from '@/app/menu';
import { totalWeight, type Customer360, type CustomerHealth, type HealthSettings, type UpsellSuggestion } from '@/types/customerSuccess';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: vi.fn() },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'CS A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { Customer360Panel } = await import('@/components/customerSuccess/Customer360Panel');
const { CustomerSuccessPage } = await import('./CustomerSuccessPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path="*" element={el} /></Routes>
        </MemoryRouter>
      </ToastProvider></QueryClientProvider>,
    );
  });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 1500)}`); await tick(); }
};
const click = async (el: Element | null | undefined) => { await act(async () => { (el as HTMLElement).click(); }); };
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text);
const setValue = async (el: HTMLInputElement, value: string) => {
  await act(async () => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(el, value);
    el.dispatchEvent(new Event('input', { bubbles: true }));
  });
};

const health = (o: Partial<CustomerHealth> = {}): CustomerHealth => ({
  customerId: 9, customerCode: 'KH000009', customerName: 'ACME', customerStatus: 'ACTIVE', ownerUserId: 7, ownerName: 'CS A',
  score: 58, band: 'AT_RISK', previousScore: 100, previousBand: 'HEALTHY', bandChangedAt: '2026-12-18T02:00:00Z',
  overdueAmount: 30_000_000, maxOverdueDays: 30, openTickets: 1, slaBreachedTickets: 1, csatAverage: 3, csatResponses: 1, lateProjects: 0,
  daysSinceLastContact: 45, expiringServices: 0, computedAt: '2026-12-18T02:00:00Z',
  factors: [
    { code: 'OVERDUE_DEBT', weight: 25, penalty: 12.5, severity: 0.5, value: 30_000_000 },
    { code: 'LOW_CSAT', weight: 15, penalty: 3.8, severity: 0.25, value: 3 },
    { code: 'LATE_PROJECTS', weight: 15, penalty: 0, severity: 0, value: 0 },
  ],
  history: [], ...o,
});

const c360 = (o: Partial<Customer360> = {}): Customer360 => ({
  customer: { id: 9, code: 'KH000009', name: 'ACME', status: 'ACTIVE', ownerUserId: 7, ownerName: 'CS A' },
  health: health(),
  sales: null,
  finance: {
    totalReceivable: 100_000_000, paid: 70_000_000, remaining: 30_000_000, overdueAmount: 30_000_000, overdueCount: 1,
    openInstallments: [{ id: 1, contractId: 3, contractCode: 'HD000003', installmentNo: 2, name: 'Đợt 2', amount: 30_000_000, paidAmount: 0, remainingAmount: 30_000_000, dueDate: '2026-11-18', status: 'OVERDUE', isOverdue: true, daysOverdue: 30 }],
    recentPayments: [],
  },
  installedProducts: [{
    id: 4, customerId: 9, productId: 2, productCode: 'HRO', productName: 'HrOnline', moduleId: null, moduleName: null, productLine: 'HRONLINE', licenseType: 'SUBSCRIPTION',
    itemType: 'LICENSE', quantity: 50, unit: 'user', activeUsers: 48, activeUsersUpdatedAt: null, contractId: 3, contractCode: 'HD000003', contractStatus: 'SIGNED',
    startDate: '2026-01-01', endDate: '2027-01-01', goLiveDate: '2026-12-01', status: 'ACTIVE',
  }],
  services: [{ contractId: 3, contractCode: 'HD000003', contractTitle: 'HĐ', kind: 'WARRANTY', startDate: '2026-01-01', endDate: '2027-01-10', daysRemaining: 23, state: 'EXPIRING' }],
  projects: null,
  tickets: {
    open: 1, slaBreached: 1, csatAverage: 3, csatResponses: 1,
    items: [{ id: 6, code: 'TK000006', title: 'Lỗi chấm công', ticketType: 'BUG', priority: 'HIGH', status: 'PROCESSING', createdAt: '2026-12-01T00:00:00Z', resolutionDueAt: '2026-12-02T00:00:00Z', slaState: 'BREACHED', satisfactionScore: null }],
  },
  ...o,
});

const settings: HealthSettings = {
  weightOverdueDebt: 25, weightSlaBreaches: 15, weightOpenTickets: 10, weightLowCsat: 15, weightLateProjects: 15, weightInactivity: 10, weightExpiringServices: 10, weightLowUsage: 0,
  overdueDaysForFullPenalty: 60, openTicketsForFullPenalty: 5, slaBreachesForFullPenalty: 3, slaLookbackDays: 90, csatTarget: 4, csatLookbackDays: 180,
  inactivityWarnDays: 30, inactivityFullDays: 90, expiringWithinDays: 60, healthyMinScore: 70, atRiskMinScore: 40, licenceUsageThresholdPercent: 90, lowUsageThresholdPercent: 30, usageLookbackDays: 90,
};

const suggestion: UpsellSuggestion = {
  kind: 'NEAR_LICENCE_LIMIT', customerId: 9, customerCode: 'KH000009', customerName: 'ACME', ownerUserId: 7, ownerName: 'CS A', healthBand: 'AT_RISK',
  productId: 2, productCode: 'HRO', productName: 'HrOnline', productLine: 'HRONLINE', moduleId: null, moduleName: null, installedProductId: 4,
  quantity: 50, unit: 'user', activeUsers: 48, usagePercent: 96,
};

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set();
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('customer success menu & helpers', () => {
  it('shows the page in the menu only with customer_success.view', () => {
    const keys = (p: Set<string>) => visibleMenuGroups(menu, (x) => typeof x === 'string' && p.has(x)).flatMap((g) => g.items.map((i) => i.key));
    expect(keys(new Set(['customers.view']))).not.toContain('customerSuccess');
    expect(keys(new Set(['customer_success.view']))).toContain('customerSuccess');
  });

  it('sums the seven weights', () => {
    expect(totalWeight(settings)).toBe(100);
    expect(totalWeight({ ...settings, weightInactivity: 20 })).toBe(110);
  });
});

describe('Customer 360 panel', () => {
  it('renders health factors, debt, installed products, services and SLA; hides sections without access', async () => {
    perms = new Set(['customer_success.view', 'contracts.view']);
    get.mockResolvedValue(c360());
    await render(<Customer360Panel customerId={9} />);
    await waitFor(() => !!body().querySelector('[data-testid="customer-360"]'));
    expect(get).toHaveBeenCalledWith('customer-success/customers/9/360', undefined, expect.anything());
    expect(body().querySelector('[data-testid="health-score"]')?.textContent).toContain('58');
    expect(body().textContent).toContain('Có rủi ro');
    expect(body().querySelector('[data-testid="factor-OVERDUE_DEBT"]')?.textContent).toContain('12,5');
    expect(body().textContent).toContain('HrOnline');
    expect(body().textContent).toContain('Sắp hết hạn');
    expect(body().textContent).toContain('Vi phạm SLA');
    expect(body().textContent).toContain('Bạn không có quyền xem phần này.');
    // no manage permission → no usage edit, no recompute
    expect(body().querySelector('[aria-label="Ghi nhận số người dùng"]')).toBeNull();
    expect(button('Tính lại')).toBeUndefined();
  });

  it('records active users with customer_success.manage', async () => {
    perms = new Set(['customer_success.view', 'customer_success.manage']);
    get.mockResolvedValue(c360());
    put.mockResolvedValue({});
    await render(<Customer360Panel customerId={9} />);
    await waitFor(() => !!body().querySelector('[aria-label="Ghi nhận số người dùng"]'));
    await click(body().querySelector('[aria-label="Ghi nhận số người dùng"]'));
    const input = body().querySelector('[role="dialog"] input') as HTMLInputElement;
    await setValue(input, '50');
    await click(button('Lưu'));
    await waitFor(() => put.mock.calls.length > 0);
    expect(put).toHaveBeenCalledWith('customer-success/installed-products/4/usage', { activeUsers: 50 });
  });
});

describe('Customer success page', () => {
  it('lists churn risk with summary tiles and recompute-all for managers', async () => {
    perms = new Set(['customer_success.view', 'customer_success.manage']);
    get.mockImplementation((path: string) => Promise.resolve(path === 'customer-success/health/summary'
      ? { CRITICAL: 2, AT_RISK: 5, HEALTHY: 30 }
      : { items: [health()], total: 1, page: 1, pageSize: 20 }));
    post.mockResolvedValue({ customers: 37, bandChanges: 1, installedProductStatusChanges: 0 });
    await render(<CustomerSuccessPage />);
    await waitFor(() => body().textContent!.includes('ACME'));
    expect(body().querySelector('[data-testid="band-AT_RISK"]')?.textContent).toContain('5');
    expect(body().textContent).toContain('Công nợ quá hạn −12,5');
    await click(button('Tính lại tất cả'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('customer-success/health/recompute');
  });

  it('creates an upsell opportunity from a suggestion', async () => {
    perms = new Set(['customer_success.view', 'opportunities.create']);
    get.mockImplementation((path: string) => Promise.resolve(path === 'customer-success/upsell'
      ? { items: [suggestion], total: 1, page: 1, pageSize: 20 }
      : { items: [], total: 0, page: 1, pageSize: 20 }));
    post.mockResolvedValue({ id: 77 });
    await render(<CustomerSuccessPage />);
    await click(button('Cơ hội bán thêm'));
    await waitFor(() => body().textContent!.includes('48/50 user (96%)'));
    await click(button('Tạo cơ hội'));
    const money = body().querySelector('[role="dialog"] input[aria-label="Giá trị dự kiến (VND)"]') as HTMLInputElement;
    await setValue(money, '20000000');
    const dialogButtons = [...body().querySelectorAll('[role="dialog"] button')].filter((b) => b.textContent === 'Tạo cơ hội');
    await click(dialogButtons[dialogButtons.length - 1]);
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('customer-success/upsell/opportunities', {
      customerId: 9, kind: 'NEAR_LICENCE_LIMIT', productId: 2, moduleId: null, estimatedValue: 20_000_000, expectedCloseDate: null,
    });
  });

  it('hides create-opportunity without opportunities.create and blocks saving settings unless weights total 100', async () => {
    perms = new Set(['customer_success.view', 'customer_success.manage']);
    get.mockImplementation((path: string) => Promise.resolve(path === 'customer-success/settings' ? settings
      : path === 'customer-success/upsell' ? { items: [suggestion], total: 1, page: 1, pageSize: 20 } : { items: [], total: 0, page: 1, pageSize: 20 }));
    put.mockResolvedValue(settings);
    await render(<CustomerSuccessPage />);
    await click(button('Cơ hội bán thêm'));
    await waitFor(() => body().textContent!.includes('HrOnline'));
    expect(button('Tạo cơ hội')).toBeUndefined();
    await click(button('Cấu hình điểm sức khỏe'));
    await waitFor(() => !!body().querySelector('[data-testid="total-weight"]'));
    expect(body().querySelector('[data-testid="total-weight"]')?.textContent).toContain('100/100');
    await setValue(body().querySelector('input[aria-label="weightInactivity"]') as HTMLInputElement, '20');
    expect(body().querySelector('[data-testid="total-weight"]')?.textContent).toContain('110/100');
    expect((button('Lưu') as HTMLButtonElement).disabled).toBe(true);
    await setValue(body().querySelector('input[aria-label="weightExpiringServices"]') as HTMLInputElement, '0');
    await click(button('Lưu'));
    await waitFor(() => put.mock.calls.length > 0);
    expect(put).toHaveBeenCalledWith('customer-success/settings', expect.objectContaining({ weightInactivity: 20, weightExpiringServices: 0 }));
  });
});
