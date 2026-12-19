// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import { chartDrill, hasChartDrill, kpiDrill, NONE } from '@/lib/dashboardDrill';
import type { PermissionRequirement } from '@/lib/permissions';

const get = vi.fn();
const download = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), download: (...a: unknown[]) => download(...a), post: vi.fn(), put: vi.fn(), del: vi.fn() },
}));
let perms = new Set<string>();
const can = (p?: PermissionRequirement): boolean => {
  if (!p) return true;
  if (typeof p === 'string') return perms.has(p);
  if (Array.isArray(p)) return p.every((x) => can(x));
  return (p as { anyOf: PermissionRequirement[] }).anyOf.some((x) => can(x));
};
vi.mock('@/lib/auth', () => ({ useAuth: () => ({ user: { id: 1, fullName: 'Admin' }, can }), useCan: () => can }));

const { default: DashboardPage } = await import('@/pages/dashboard/DashboardPage');
const { default: ReportsPage } = await import('@/pages/reports/ReportsPage');
const { ModulesPage, ContractAppendicesPage, WebhookManagementPage, PaymentSettingsPage, AutomationSettingsPage } = await import('./MenuPages');
const { ResultsPage } = await import('@/pages/discovery/DiscoveryPages');
const { OnTimeResolutionTile, ProjectCostTiles } = await import('@/pages/dashboard/DeliveryKpiExtras');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element, url = '/') => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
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
const click = async (el: Element | null | undefined) => {
  if (!el) throw new Error(`element not found; html: ${body().innerHTML.slice(0, 1500)}`);
  await act(async () => { (el as HTMLElement).click(); });
};
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.includes(text));
const calls = (path: string) => get.mock.calls.filter((c) => c[0] === path);
const paged = <T,>(items: T[]) => ({ items, total: items.length, page: 1, pageSize: 20 });

const executive = {
  period: { from: '2026-12-01T00:00:00', to: '2027-01-01T00:00:00' },
  leads: { total: 12, newInPeriod: 3, qualified: 2, hot: 1 },
  customers: { total: 5, active: 4 },
  opportunities: { openCount: 2, pipelineValue: 1_250_000_000, weightedValue: 400_000_000 },
  revenue: { signedContracts: 1, signedRevenue: 500_000_000, collectedRevenue: 100_000_000 },
  receivables: { outstanding: 400_000_000, overdue: 50_000_000, overdueInstallments: 1 },
  quotationsAwaitingResponse: { count: 2, amount: 90_000_000 },
  contractsAwaitingSignature: { count: 0, amount: 0 },
  tasks: { open: 7, overdue: 0 },
  contractsUpForRenewal: 2,
  renewalTermsExpiringIn90Days: 3,
};

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set();
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset();
  download.mockReset();
  download.mockResolvedValue(undefined);
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('dashboard drill mapping', () => {
  it('maps KPI tiles and chart bars to record lists, empty grouping values to _NONE', () => {
    expect(kpiDrill('overview', 'contractsUpForRenewal')).toEqual({ kind: 'renewal-terms', params: {} });
    expect(kpiDrill('winLoss', 'lostCount')).toEqual({ kind: 'opportunities', params: { segment: 'lost' } });
    expect(kpiDrill('winLoss', 'winRate')).toBeNull();
    expect(chartDrill('revenueByOwner', { ownerUserId: null })).toEqual({ kind: 'contracts', params: { rowOwner: NONE } });
    expect(chartDrill('pipelineByStage', { stage: 'PROPOSAL' })?.params).toEqual({ stage: 'PROPOSAL' });
    expect(hasChartDrill('revenueByMonth')).toBe(true);
    expect(hasChartDrill('unknownDataset')).toBe(false);
  });
});

describe('executive dashboard', () => {
  it('opens the records behind a KPI tile with the dashboard filters and exports the dashboard', async () => {
    perms = new Set(['dashboard.view']);
    get.mockImplementation((path: string) => {
      if (path === 'dashboard/executive') return Promise.resolve(executive);
      if (path === 'dashboard/drill') return Promise.resolve({ columns: [{ key: 'name', title: 'Tên' }], rows: [{ name: 'Lead A', _link: '/leads/1' }], totals: { count: 1 } });
      return Promise.resolve(paged([]));
    });
    await render(<DashboardPage kind="executive" />);
    await waitFor(() => !!body().querySelector('[data-testid="drill-leads-hot"]'));
    await click(body().querySelector('[data-testid="drill-leads-hot"]'));
    await waitFor(() => calls('dashboard/drill').length > 0);
    expect(calls('dashboard/drill')[0][1]).toMatchObject({ kind: 'leads', segment: 'hot' });
    await waitFor(() => body().textContent!.includes('Lead A'));

    await click(button(i18n.t('reportsMenuX.exportPdf')));
    expect(download).toHaveBeenCalledWith('dashboard/executive/export', 'dashboard-executive.pdf', expect.objectContaining({ format: 'pdf' }));
  });

  it('labels the renewal KPIs', async () => {
    perms = new Set(['dashboard.view']);
    get.mockImplementation((path: string) => Promise.resolve(path === 'dashboard/executive' ? executive : paged([])));
    await render(<DashboardPage kind="executive" />);
    await waitFor(() => body().textContent!.includes(i18n.t('dashboard.kpi.overview.contractsUpForRenewal')));
    expect(body().textContent).toContain(i18n.t('dashboard.kpi.overview.renewalTermsExpiringIn90Days'));
  });
});

describe('reports deep links', () => {
  it('?report= selects the tabular report and the PDF button exports it', async () => {
    perms = new Set(['dashboard.view', 'receivables.view']);
    get.mockImplementation(() => Promise.resolve([]));
    await render(<ReportsPage />, '/reports?tab=tables&report=receivables');
    await waitFor(() => calls('reports/receivables').length > 0);
    expect(calls('reports/sales-by-owner')).toHaveLength(0);
    await click(button(i18n.t('reportsMenuX.downloadPdf')));
    expect(download).toHaveBeenCalledWith('reports/receivables', 'receivables.pdf', expect.objectContaining({ format: 'pdf' }));
  });

  it('ignores a report the user may not open', async () => {
    perms = new Set(['dashboard.view']);
    get.mockImplementation(() => Promise.resolve([]));
    await render(<ReportsPage />, '/reports?tab=tables&report=receivables');
    await waitFor(() => get.mock.calls.some((c) => String(c[0]).startsWith('reports/')));
    expect(calls('reports/receivables')).toHaveLength(0);
  });
});

describe('discovery results deep links', () => {
  it('?status=all lists every status; no parameter means pending verification (NEW)', async () => {
    perms = new Set(['discovery.view']);
    get.mockImplementation(() => Promise.resolve(paged([])));
    await render(<ResultsPage />, '/discovery/results?status=all');
    await waitFor(() => calls('discovery/results').length > 0);
    expect(calls('discovery/results')[0][1]).not.toHaveProperty('status');
    act(() => root.unmount());
    root = createRoot(host);
    get.mockClear();
    await render(<ResultsPage />, '/discovery/results');
    await waitFor(() => calls('discovery/results').length > 0);
    expect(calls('discovery/results')[0][1]).toMatchObject({ status: 'NEW' });
  });
});

describe('menu pages', () => {
  it('module catalogue lists modules with their contract count', async () => {
    perms = new Set(['products.view']);
    get.mockImplementation((path: string) => Promise.resolve(path === 'product-modules'
      ? paged([{ id: 1, productId: 9, productCode: 'HRO', productName: 'HrOnline', productLine: 'HRONLINE', productIsActive: true, code: 'PAYROLL', name: 'Tính lương', isActive: true, contractCount: 4 }])
      : paged([])));
    await render(<ModulesPage />, '/products/modules');
    await waitFor(() => body().textContent!.includes('Tính lương'));
    expect(body().textContent).toContain('PAYROLL');
    expect(body().textContent).toContain('HrOnline');
  });

  it('contract appendices list links to the contract and filters by status', async () => {
    perms = new Set(['contracts.view']);
    get.mockImplementation((path: string) => Promise.resolve(path === 'contract-appendices'
      ? paged([{ id: 3, contractId: 12, contractCode: 'HD0012', contractTitle: 'HĐ HrOnline', customerId: 4, customerName: 'ACME', appendixNumber: 'PL-01', title: 'Bổ sung module', effectiveDate: '2026-12-01', status: 'PENDING_APPROVAL', valueDelta: 10_000_000, currency: 'VND', createdAt: '2026-11-30T00:00:00Z' }])
      : paged([])));
    await render(<ContractAppendicesPage />, '/contracts/appendices');
    await waitFor(() => body().textContent!.includes('PL-01'));
    expect(body().querySelector('a[href="/contracts/12"]')).not.toBeNull();
    expect(body().textContent).toContain(i18n.t('salesDocs.status.appendix.PENDING_APPROVAL'));
    const select = body().querySelector(`select[aria-label="${i18n.t('common.status')}"]`) as HTMLSelectElement;
    await act(async () => {
      const setter = Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value')!.set!;
      setter.call(select, 'APPROVED');
      select.dispatchEvent(new Event('change', { bubbles: true }));
    });
    await waitFor(() => calls('contract-appendices').some((c) => (c[1] as { status?: string }).status === 'APPROVED'));
  });

  it('webhook management shows the deliveries of a subscription', async () => {
    perms = new Set(['integration.manage']);
    get.mockImplementation((path: string) => {
      if (path === 'integration/webhook-subscriptions')
        return Promise.resolve([{ id: 3, applicationId: 2, applicationCode: 'WEB', applicationName: 'Website HrOnline', applicationIsActive: true, name: 'Lead hook', url: 'https://example.test/hook', eventTypes: ['lead.created'], isActive: true, pendingCount: 1, failedCount: 2, sentLast7Days: 5, createdAt: '2026-12-01T00:00:00Z' }]);
      if (path === 'integration/sync-logs') return Promise.resolve(paged([{ id: 77, eventType: 'lead.created', entityType: 'LEAD', entityId: 5, status: 'FAILED', attempts: 3, lastError: 'HTTP 500' }]));
      return Promise.resolve(paged([]));
    });
    await render(<WebhookManagementPage />, '/integration/webhooks');
    await waitFor(() => body().textContent!.includes('Lead hook'));
    expect(body().querySelector('a[href="/integration/applications/2"]')).not.toBeNull();
    await click([...body().querySelectorAll('tr')].find((r) => r.textContent?.includes('Lead hook')));
    await waitFor(() => body().textContent!.includes('HTTP 500'));
    expect(calls('integration/sync-logs')[0][1]).toMatchObject({ subscriptionId: 3 });
  });

  it('payment settings shows the configuration state, the queues and the reminder form', async () => {
    perms = new Set(['settings.manage']);
    get.mockImplementation((path: string) => {
      if (path === 'settings/payments')
        return Promise.resolve({
          bankWebhookConfigured: false, bankWebhookPath: '/api/integration/v1/payments/bank-webhook', timestampHeader: 'X-Timestamp', signatureHeader: 'X-Signature',
          eSignConfigured: true, eSignProvider: 'VNPT', eSignCallbackConfigured: true, eSignCallbackPath: '/api/integration/v1/esign/callback',
          quotationAutoApproveBelow: 0, sellerDetailsComplete: false, missingSellerFields: ['TaxCode'], unmatchedBankTransactions: 2,
          paymentsPendingConfirmation: 1, paymentProofsPending: 0, reminders: { paymentDueDays: [7, 3], notifyAccountants: true, defaultActivityReminderMinutes: 15 },
        });
      if (path === 'settings/reminders') return Promise.resolve({ value: { paymentDueDays: [7, 3], notifyAccountants: true, defaultActivityReminderMinutes: 15 } });
      return Promise.resolve(paged([]));
    });
    await render(<PaymentSettingsPage />, '/system/payment-settings');
    await waitFor(() => body().textContent!.includes('/api/integration/v1/payments/bank-webhook'));
    expect(body().textContent).toContain(i18n.t('reportsMenuX.payments.sellerMissing', { fields: 'TaxCode' }));
    expect(body().textContent).toContain(i18n.t('reportsMenuX.payments.autoApproveOff'));
    expect(body().querySelector('a[href="/payments/bank-transactions"]')?.textContent).toBe('2');
    await waitFor(() => body().textContent!.includes(i18n.t('workspace.settings.reminders')));
  });

  it('automation settings lists the workflow run limits and their effect', async () => {
    perms = new Set(['automation.view']);
    get.mockImplementation((path: string) => Promise.resolve(path === 'automation/settings' ? {
      maxCausationDepth: 3, maxStepsPerExecution: 50, maxDelayDays: 30, defaultMaxRunsPerEntityPerDay: 5, staleOpportunityDays: 14, dispatchIntervalSeconds: 10,
      scanIntervalMinutes: 5, taskOverdueLookbackDays: 7, workersEnabled: true, integrationLogRetentionDays: 90, messageLogRetentionDays: null, autoPurgeEnabled: false,
      workflows: [{ id: 8, code: 'WF_LEAD', name: 'Chào lead mới', status: 'ACTIVE', triggerEvent: 'lead.created', maxRunsPerEntityPerDay: 2, runsLast24h: 6, skippedByLimitLast24h: 1, skippedByDepthLast24h: 0 }],
    } : paged([])));
    await render(<AutomationSettingsPage />, '/automation/settings');
    await waitFor(() => body().textContent!.includes('Chào lead mới'));
    expect(body().textContent).toContain(i18n.t('reportsMenuX.automation.days', { count: 90 }));
    expect(body().querySelector('a[href="/system/workspace"]')).not.toBeNull();
  });
});

describe('delivery KPI tiles', () => {
  it('shows budget vs actual cost of the running projects and flags overruns', async () => {
    await render(<ProjectCostTiles costs={{ projects: 3, budgetedProjects: 2, budget: 100_000_000, actualCost: 120_000_000, budgetedActualCost: 110_000_000, variance: 10_000_000, budgetUsedPercent: 110, overBudgetProjects: 1 }} />);
    expect(body().textContent).toContain(i18n.t('reportsMenuX.costs.budgetedOf', { budgeted: 2, total: 3 }));
    expect(body().querySelector('[data-testid="kpi-overBudget"]')?.textContent).toContain('1');
    await render(<ProjectCostTiles costs={{ projects: 2, budgetedProjects: 0, budget: null, actualCost: 5_000_000, budgetedActualCost: 0, variance: null, budgetUsedPercent: null, overBudgetProjects: 0 }} />);
    expect(body().querySelector('[data-testid="kpi-budget"]')?.textContent).toContain(i18n.t('reportsMenuX.costs.notConfigured'));
  });

  it('shows the on-time resolution rate only when the API returns it', async () => {
    await render(<OnTimeResolutionTile kpis={{ onTimeResolutionRateLast30Days: 75, resolvedOnTimeLast30Days: 3, resolvedLast30Days: 4 } as never} />);
    expect(body().textContent).toContain(i18n.t('reportsMenuX.onTimeResolutionHint', { onTime: 3, total: 4 }));
    await render(<OnTimeResolutionTile kpis={{} as never} />);
    expect(body().querySelector('[data-testid="kpi-onTimeResolution"]')).toBeNull();
  });
});
