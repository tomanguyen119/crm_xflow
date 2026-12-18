// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import { drillLink, filtersFromSearch } from '@/lib/drilldown';
import { buildDashboard } from '@/lib/dashboard';
import { menu, visibleMenuGroups } from '@/app/menu';
import type { DeliveryDashboard, PortalProjectOverview } from '@/types/deliveryDashboards';

const get = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: vi.fn(), put: vi.fn(), del: vi.fn() },
}));
let perms = new Set<string>(['projects.view', 'tickets.view']);
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'PM A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { ProjectDashboardPage, SupportDashboardPage } = await import('./DeliveryDashboardPages');
const { PortalMilestonesCard, PortalProjectProgressLine } = await import('@/components/portal/PortalProjectOverview');
const { default: ProjectsPage } = await import('@/pages/projects/ProjectsPage');
const { TicketsPage } = await import('@/pages/support/SupportPages');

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
const href = (testId: string) => body().querySelector(`[data-testid="${testId}"]`)?.getAttribute('href');

const dashboard = (o: Partial<DeliveryDashboard> = {}): DeliveryDashboard => ({
  delayedProjects: [{ id: 5, code: 'DA000005', name: 'Triển khai HrOnline', customerName: 'ACME', status: 'CONFIGURATION', progressPercent: 40, healthStatus: 'RED', plannedEndDate: '2026-12-01', overdueTasks: 2 }],
  pendingCustomerApprovals: 3, pendingDataReviews: 0, slaComplianceLast30Days: 92.5, ticketsResolvedLast30Days: 8,
  projects: {
    inProgress: 4, late: 2, averageProgress: 55.5, completed: 3, completedOnTime: 2, onTimeRate: 66.7, acceptanceApproved: 1, acceptanceDecided: 2, acceptanceRate: 50,
    pendingAcceptance: 1, byStatus: [{ key: 'CONFIGURATION', count: 3 }, { key: 'COMPLETED', count: 3 }], byProductLine: [{ key: 'HRONLINE', count: 5 }, { key: null, count: 1 }],
    workload: [{ userId: 11, fullName: 'Tư vấn B', openTasks: 7, overdueTasks: 2, projects: 2 }],
  },
  support: {
    new: 3, processing: 5, slaOverdue: 1, open: 9, averageFirstResponseHoursLast30Days: 1.5, averageResolutionHoursLast30Days: 20.2, averageCsatLast90Days: 4.5,
    csatResponsesLast90Days: 6, openByProductLine: [{ key: 'HRONLINE', count: 4 }], openByType: [{ key: 'BUG', count: 2 }], openByPriority: [{ key: 'HIGH', count: 3 }],
    scopeAssigneeUserId: null,
  },
  ...o,
});

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['projects.view', 'tickets.view']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('drill-down helpers', () => {
  it('builds links without empty values and reads only allowed keys from the URL', () => {
    expect(drillLink('/tickets', { status: 'NEW', assigneeUserId: null, openOnly: '' })).toBe('/tickets?status=NEW');
    expect(filtersFromSearch('?bucket=LATE&evil=1', ['bucket', 'status'])).toEqual({ bucket: 'LATE' });
    expect(filtersFromSearch('', ['status'], { openOnly: 'true' })).toEqual({ openOnly: 'true' });
  });

  it('shows the dashboards in the menu by module permission', () => {
    perms = new Set(['projects.view']);
    const keys = visibleMenuGroups(menu, (p) => typeof p === 'string' && perms.has(p)).flatMap((g) => g.items.map((i) => i.key));
    expect(keys).toContain('projectDash');
    expect(keys).not.toContain('supportDash');
  });

  it('puts the executive delivery figures in their own translated group', () => {
    const m = buildDashboard({ delivery: { projectsInProgress: 4, lateProjects: 2, openTickets: null } });
    const g = m.kpiGroups.find((x) => x.key === 'delivery')!;
    expect(g.tiles.map((t) => t.key)).toEqual(['projectsInProgress', 'lateProjects']);
    expect(g.tiles.find((t) => t.key === 'lateProjects')!.alert).toBe(true);
  });
});

describe('ProjectDashboardPage', () => {
  it('renders the project KPIs with links to the filtered project list', async () => {
    get.mockResolvedValue(dashboard());
    await render(<ProjectDashboardPage />);
    await waitFor(() => !!body().querySelector('[data-testid="project-dashboard"]'));
    expect(get).toHaveBeenCalledWith('dashboard/delivery', { section: 'projects' });
    expect(href('kpi-inProgress')).toBe('/projects?bucket=ACTIVE');
    expect(href('kpi-late')).toBe('/projects?bucket=LATE');
    expect(href('kpi-onTime')).toBe('/projects?bucket=COMPLETED_ON_TIME');
    const text = body().textContent!;
    expect(text).toContain('Dashboard dự án');
    expect(text).toContain('2/3');
    expect(text).toContain('Tư vấn B');
    expect(text).toContain('Chưa xác định');   // projects without product line
    expect(body().querySelector('a[href="/projects?productLine=HRONLINE"]')).not.toBeNull();
    expect(body().querySelector('a[href="/projects?status=CONFIGURATION"]')).not.toBeNull();
    expect(body().querySelector('a[href="/projects/5"]')).not.toBeNull();
  });
});

describe('SupportDashboardPage', () => {
  it('links every figure to the ticket list and keeps an own-assignments scope on the links', async () => {
    const d = dashboard();
    get.mockResolvedValue({ ...d, support: { ...d.support!, scopeAssigneeUserId: 7 } });
    await render(<SupportDashboardPage />);
    await waitFor(() => !!body().querySelector('[data-testid="support-dashboard"]'));
    expect(get).toHaveBeenCalledWith('dashboard/delivery', { section: 'support' });
    expect(href('kpi-new')).toBe('/tickets?status=NEW&assigneeUserId=7');
    expect(href('kpi-slaOverdue')).toBe('/tickets?statusGroup=SLA_OVERDUE&assigneeUserId=7');
    expect(href('kpi-processing')).toBe('/tickets?statusGroup=PROCESSING&assigneeUserId=7');
    expect(body().querySelector('a[href="/tickets?ticketType=BUG&openOnly=true&assigneeUserId=7"]')).not.toBeNull();
    expect(body().textContent).toContain('4,5/5');
  });
});

describe('list pages read drill-down filters from the URL', () => {
  it('projects list sends the bucket', async () => {
    get.mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 20 });
    await render(<ProjectsPage />, '/projects?bucket=LATE');
    await waitFor(() => get.mock.calls.length > 0);
    expect(get.mock.calls[0][0]).toBe('projects');
    expect(get.mock.calls[0][1]).toMatchObject({ bucket: 'LATE' });
  });

  it('tickets list uses the URL filters instead of the open-only default', async () => {
    get.mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 20 });
    await render(<TicketsPage />, '/tickets?statusGroup=SLA_OVERDUE&assigneeUserId=7');
    await waitFor(() => get.mock.calls.some((c) => c[0] === 'tickets'));
    const call = get.mock.calls.find((c) => c[0] === 'tickets')!;
    expect(call[1]).toMatchObject({ statusGroup: 'SLA_OVERDUE', assigneeUserId: '7' });
    expect(call[1]).not.toHaveProperty('openOnly');
  });
});

describe('portal project overview', () => {
  const overview: PortalProjectOverview = {
    projects: [{ projectId: 3, code: 'DA3', name: 'HrOnline', status: 'CONFIGURATION', progressPercent: 40, currentPhaseCode: 'CONFIGURATION', currentPhaseName: 'Cấu hình',
      tasksTotal: 9, tasksInProgress: 2, tasksDone: 4, tasksWaitingCustomer: 1, tasksOverdue: 1 }],
    upcomingMilestones: [
      { kind: 'APPROVAL', id: 8, projectId: 3, projectName: 'HrOnline', title: 'Biên bản nghiệm thu', approvalType: 'ACCEPTANCE', date: '2026-12-10T02:00:00Z', isOverdue: false },
      { kind: 'MILESTONE', id: 21, projectId: 3, projectName: 'HrOnline', title: 'Go-live', approvalType: null, date: '2027-01-15', isOverdue: false },
    ],
  };

  it('shows the current phase and task counts linking into the project', async () => {
    await render(<PortalProjectProgressLine progress={overview.projects[0]} />);
    const line = body().querySelector('[data-testid="portal-progress-3"]')!;
    expect(line.textContent).toContain('Giai đoạn hiện tại: Cấu hình');
    expect(line.textContent).toContain('Chờ quý khách: 1');
    expect(line.textContent).toContain('Quá hạn: 1');
    expect([...line.querySelectorAll('a')].every((a) => a.getAttribute('href') === '/portal/projects/3?tab=progress')).toBe(true);
  });

  it('lists acceptance approvals (to the approvals tab) and milestone tasks', async () => {
    await render(<PortalMilestonesCard overview={overview} />);
    const list = body().querySelector('[data-testid="portal-milestones"]')!;
    expect(list.querySelector('a[href="/portal/projects/3?tab=approvals"]')!.textContent).toBe('Biên bản nghiệm thu');
    expect(list.querySelector('a[href="/portal/projects/3?tab=progress"]')!.textContent).toBe('Go-live');
    expect(list.textContent).toContain('Nghiệm thu – chờ quý khách duyệt');
  });
});
