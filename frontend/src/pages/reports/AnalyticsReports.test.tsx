// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import { drillQuery, emptyFilters, formatCell, formatValue } from '@/lib/analyticsReports';
import type { ProjectCostSummary, ReportBook, ReportTableResult } from '@/types/analyticsReports';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
const del = vi.fn();
const download = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: {
    get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: (...a: unknown[]) => del(...a),
    download: (...a: unknown[]) => download(...a),
  },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Quản lý' }, can: (p: string | { anyOf: string[] }) => (typeof p === 'string' ? perms.has(p) : p.anyOf.some((x) => perms.has(x))) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { default: ReportsPage } = await import('./ReportsPage');
const { ProjectCostsPanel } = await import('@/pages/projects/ProjectCostsPanel');
const { MarketingEfficiencyTiles } = await import('@/pages/dashboard/MarketingEfficiencyTiles');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element, url = '/', path = '/') => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path={path} element={el} /></Routes>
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
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const dialog = () => body().querySelector('[role="dialog"]') as HTMLElement | null;

const projectBook = (): ReportBook => ({
  name: 'projects', title: 'Báo cáo triển khai dự án', from: '2026-12-01T00:00:00', to: '2026-12-19T00:00:00', notes: [],
  kpis: [
    { key: 'late', title: 'Trễ hạn', value: 2, type: 'number', drill: { kind: 'projects', params: { bucket: 'late' } } },
    { key: 'onTimeRate', title: 'Tỷ lệ', value: 75, type: 'percent', drill: null },
    { key: 'avgScheduleVarianceDays', title: 'Chênh lệch', value: 3.5, type: 'days' },
  ],
  sections: [{
    key: 'byStatus', title: 'Dự án theo trạng thái',
    columns: [{ key: 'status', title: 'Trạng thái', type: 'text' }, { key: 'projects', title: 'Số dự án', type: 'number' }],
    rows: [{ status: 'UAT', projects: 4, _drill: { projects: { kind: 'projects', params: { status: 'UAT' } } } }],
    totals: { projects: 4 },
  }],
});

const drillTable = (): ReportTableResult => ({
  name: 'projects-projects', title: 'Danh sách dự án', from: '2026-12-01T00:00:00', to: '2026-12-19T00:00:00',
  columns: [{ key: 'code', title: 'Mã', type: 'text' }, { key: 'status', title: 'Trạng thái', type: 'text' }, { key: 'budget', title: 'Ngân sách', type: 'money' }],
  rows: [{ code: 'DA000005', status: 'CONFIGURATION', budget: 120000000, _link: '/projects/5' }],
  totals: { count: 1 },
});

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['dashboard.view', 'projects.view', 'tickets.view', 'projects.costs.view', 'projects.costs.manage']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset(); del.mockReset(); download.mockReset();
  download.mockResolvedValue(undefined);
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('analytics report helpers', () => {
  it('formats cells by type and translates codes per context', () => {
    expect(formatValue(75, 'percent')).toBe('75%');
    expect(formatValue(3.5, 'days')).toBe('3,5 ngày');
    expect(formatValue(null, 'money')).toBe('—');
    expect(formatCell('UAT', 'text', 'status', 'byStatus')).toBe('UAT');
    expect(formatCell('IN_PROGRESS', 'text', 'status', 'tickets')).not.toBe('IN_PROGRESS');
    expect(formatCell('RENEWED', 'text', 'outcome', 'contracts')).toBe('Đã gia hạn');
    expect(formatCell('2026-03', 'text', 'month', 'byMonth')).toBe('03/2026');
  });
  it('sends the drill parameters together with the report filters', () => {
    const f = { ...emptyFilters(), from: '2026-01-01', customerId: 9 };
    expect(drillQuery({ kind: 'tickets', params: { set: 'open', aging: '8-14' } }, f)).toEqual({
      from: '2026-01-01', to: undefined, ownerUserId: undefined, productLine: undefined, customerId: 9, kind: 'tickets', set: 'open', aging: '8-14',
    });
  });
});

describe('ReportsPage analytics tabs', () => {
  it('shows only the tabs the user may open and renders the KPI tiles of the selected report', async () => {
    get.mockResolvedValue(projectBook());
    await render(<ReportsPage />, '/reports?tab=projects', '/reports');
    await waitFor(() => !!body().querySelector('[data-testid="kpi-late"]'));
    const tabs = [...body().querySelectorAll('[role="tab"]')].map((x) => x.textContent);
    expect(tabs).toEqual(['Báo cáo bảng', 'Marketing', 'Triển khai dự án', 'Ticket hỗ trợ']);   // no contracts.view → no renewals
    expect(get).toHaveBeenCalledWith('reports/analytics/projects', expect.objectContaining({ from: undefined, customerId: undefined }));
    expect(body().querySelector('[data-testid="kpi-onTimeRate"]')!.textContent).toContain('75%');
    expect(body().querySelector('[data-testid="kpi-avgScheduleVarianceDays"]')!.textContent).toContain('3,5 ngày');
    expect(body().querySelector('[data-testid="section-byStatus"]')!.textContent).toContain('Số dự án');
  });

  it('opens the records behind a KPI, links them to their detail page and exports them', async () => {
    get.mockImplementation((path: string) => Promise.resolve(path.endsWith('/drill') ? drillTable() : projectBook()));
    await render(<ReportsPage />, '/reports?tab=projects', '/reports');
    await waitFor(() => !!body().querySelector('[data-testid="kpi-late"]'));
    await click(body().querySelector('[data-testid="kpi-late"]'));
    await waitFor(() => !!dialog()?.querySelector('a[href="/projects/5"]'));
    expect(get).toHaveBeenCalledWith('reports/analytics/projects/drill', expect.objectContaining({ kind: 'projects', bucket: 'late' }));
    expect(dialog()!.textContent).toContain('1 bản ghi');
    expect(dialog()!.textContent).toContain('120.000.000');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.includes('Xuất PDF')));
    expect(download).toHaveBeenCalledWith('reports/analytics/projects/drill', 'projects-projects.pdf', expect.objectContaining({ kind: 'projects', bucket: 'late', format: 'pdf' }));
  });

  it('drills from a table cell and exports the whole report to Excel', async () => {
    get.mockImplementation((path: string) => Promise.resolve(path.endsWith('/drill') ? drillTable() : projectBook()));
    await render(<ReportsPage />, '/reports?tab=projects', '/reports');
    await waitFor(() => !!body().querySelector('[data-testid="section-byStatus"]'));
    await click(body().querySelector('[data-testid="section-byStatus"] button'));
    await waitFor(() => get.mock.calls.some((c) => c[0] === 'reports/analytics/projects/drill' && (c[1] as Record<string, unknown>).status === 'UAT'));
    await click(button('Xuất Excel'));
    expect(download).toHaveBeenCalledWith('reports/analytics/projects', 'projects.xlsx', expect.objectContaining({ format: 'xlsx' }));
  });
});

const costs = (o: Partial<ProjectCostSummary> = {}): ProjectCostSummary => ({
  projectId: 3, budget: 100_000_000, actualCost: 120_000_000, variance: 20_000_000, usedPercent: 120, canManage: true,
  byCategory: [{ category: 'LABOR', amount: 120_000_000 }],
  entries: [{ id: 11, projectId: 3, entryDate: '2026-12-10', category: 'LABOR', amount: 120_000_000, description: 'Nhân sự', createdAt: '2026-12-10T02:00:00Z', createdByName: 'PM', rowVersion: 'AAA=' }],
  ...o,
});

describe('ProjectCostsPanel', () => {
  it('shows budget vs actual with the over-budget warning and records a new cost', async () => {
    get.mockResolvedValue(costs());
    post.mockResolvedValue(costs());
    await render(<ProjectCostsPanel projectId={3} />);
    await waitFor(() => !!body().querySelector('[data-testid="cost-variance"]'));
    expect(body().querySelector('[data-testid="cost-used"]')!.textContent).toContain('120%');
    expect(body().textContent).toContain('Dự án đã vượt ngân sách kế hoạch.');
    await click(button('Ghi nhận chi phí'));
    await waitFor(() => !!dialog());
    await click(button('Lưu'));
    expect(post).not.toHaveBeenCalled();                                         // amount and description required
    await setValue(dialog()!.querySelector('#cost-amount') as HTMLInputElement, '2500000');
    await setValue(dialog()!.querySelector('#cost-description') as HTMLTextAreaElement, '  Vé máy bay  ');
    (dialog()!.querySelector('#cost-category') as HTMLSelectElement).value = 'TRAVEL';
    await act(async () => { dialog()!.querySelector('#cost-category')!.dispatchEvent(new Event('change', { bubbles: true })); });
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][0]).toBe('projects/3/costs');
    expect(post.mock.calls[0][1]).toMatchObject({ category: 'TRAVEL', amount: 2_500_000, description: 'Vé máy bay' });
  });

  it('is read-only without the right to manage costs', async () => {
    get.mockResolvedValue(costs({ canManage: false }));
    await render(<ProjectCostsPanel projectId={3} />);
    await waitFor(() => !!body().querySelector('[data-testid="project-costs"]'));
    expect(button('Ghi nhận chi phí')).toBeUndefined();
    expect(body().querySelector('button[aria-label="Xóa"]')).toBeNull();
  });
});

describe('MarketingEfficiencyTiles', () => {
  it('shows CPL, cost per won deal and e-mail rates linking to the marketing report', async () => {
    await render(<MarketingEfficiencyTiles data={{ campaignCost: 4_000_000, campaignLeads: 3, campaignWonLeads: 1, costPerLead: 1_333_333, costPerWon: 4_000_000, emailOpenRate: 50, emailClickRate: 25 }} />);
    expect(body().querySelector('[data-testid="kpi-costPerLead"]')!.textContent).toContain('1.333.333');
    expect(body().querySelector('[data-testid="kpi-emailClickRate"]')!.textContent).toContain('25%');
    expect(body().querySelector('[data-testid="kpi-costPerLead"]')!.getAttribute('href')).toBe('/reports?tab=marketing');
  });
  it('hides the message rates when they are not returned (own data scope)', async () => {
    await render(<MarketingEfficiencyTiles data={{ campaignCost: 0, campaignLeads: 0, campaignWonLeads: 0, costPerLead: null, costPerWon: null, emailOpenRate: null, emailClickRate: null }} />);
    expect(body().querySelector('[data-testid="kpi-emailOpenRate"]')).toBeNull();
    expect(body().querySelector('[data-testid="kpi-costPerLead"]')!.textContent).toContain('—');
  });
});
