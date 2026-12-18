// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { CalendarActivity, LeadScoringConfig, Session } from '@/lib/workspace';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
const del = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: (...a: unknown[]) => del(...a) },
}));
let perms = new Set<string>();
const logout = vi.fn();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Nhân viên A', dataScope: 'OWN' }, can: (p: string) => perms.has(p), logout }),
  useCan: () => (p: string) => perms.has(p),
}));
const { default: ActivitiesPage } = await import('./ActivitiesPage');
const { default: NotificationsPage } = await import('./NotificationsPage');
const { default: LeadScoringPage } = await import('./LeadScoringPage');
const { default: WorkspaceSettingsPage } = await import('./WorkspaceSettingsPage');
const { MySessionsCard, UserSessionsDialog } = await import('@/components/workspace/SessionsPanel');
const { GlobalSearch } = await import('@/components/layout/GlobalSearch');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
let location = '';
function Where() { location = useLocation().pathname; return null; }
const render = async (el: JSX.Element, url = '/', path = '/') => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path={path} element={el} /><Route path="*" element={<Where />} /></Routes>
        </MemoryRouter>
      </ToastProvider></QueryClientProvider>,
    );
  });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2500) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 2000)}`); await tick(); }
};
const button = (text: string, scope: ParentNode = body()) => [...scope.querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const dialogs = () => [...body().querySelectorAll('[role="dialog"]')] as HTMLElement[];
const paged = <T,>(items: T[]) => ({ items, total: items.length, page: 1, pageSize: 200 });

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset(); del.mockReset(); logout.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

const activity = (o: Partial<CalendarActivity> = {}): CalendarActivity => ({
  id: 11, entityType: 'LEAD', entityId: 5, entityName: 'Công ty ABC', activityType: 'MEETING', subject: 'Họp demo ABC', activityAt: '2026-12-18T03:00:00Z',
  status: 'PLANNED', userId: 7, userName: 'Nhân viên A', reminderMinutes: 15, rowVersion: 'AAAA', ...o,
});

describe('ActivitiesPage', () => {
  beforeEach(() => { perms = new Set(['activities.manage', 'tasks.view', 'tasks.manage', 'leads.view']); });
  const mockGets = (acts: CalendarActivity[]) => get.mockImplementation((path: string) => {
    if (path === 'settings/reminders') return Promise.resolve({ value: { paymentDueDays: [7, 3, 1], notifyAccountants: true, defaultActivityReminderMinutes: 30 } });
    if (path === 'activities') return Promise.resolve(paged(acts));
    if (path === 'tasks') return Promise.resolve(paged([{ id: 3, title: 'Gửi báo giá', dueAt: '2026-12-18T09:00:00Z', status: 'OPEN', priority: 'HIGH', isOverdue: false }]));
    return Promise.resolve(paged([]));
  });

  it('shows the month with activities and tasks of the visible range, and completes a planned activity', async () => {
    mockGets([activity()]);
    post.mockResolvedValue(activity({ status: 'DONE' }));
    await render(<ActivitiesPage />, '/activities?date=2026-12-18', '/activities');
    await waitFor(() => !!body().querySelector('[data-testid="cal-item-a11"]') && !!body().querySelector('[data-testid="cal-item-t3"]'));
    const actCall = get.mock.calls.find((c) => c[0] === 'activities')!;
    expect(actCall[1]).toMatchObject({ from: '2026-11-29T17:00:00.000Z', to: '2027-01-03T17:00:00.000Z', mine: true, sortDesc: false, page: 1, pageSize: 200 });
    expect(get.mock.calls.find((c) => c[0] === 'tasks')![1]).toMatchObject({ assignee: 'me', dueFrom: '2026-11-29T17:00:00.000Z' });
    expect(body().querySelector('[data-testid="period-label"]')!.textContent).toMatch(/12/);

    await click(body().querySelector('[data-testid="cal-item-a11"]'));
    await waitFor(() => !!button('Hoàn thành'));
    await click(button('Hoàn thành'));
    const prompt = dialogs().at(-1)!;
    await setValue(prompt.querySelector('textarea')!, 'Khách đồng ý demo lần 2');
    await click(button('Hoàn thành', prompt));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('activities/11/complete', { outcome: 'Khách đồng ý demo lần 2', rowVersion: 'AAAA' });
  });

  it("shows someone else's activity read-only", async () => {
    mockGets([activity({ userId: 99, userName: 'Người khác' })]);
    await render(<ActivitiesPage />, '/activities?date=2026-12-18', '/activities');
    await waitFor(() => !!body().querySelector('[data-testid="cal-item-a11"]'));
    await click(body().querySelector('[data-testid="cal-item-a11"]'));
    await waitFor(() => dialogs().length > 0);
    expect(dialogs()[0].textContent).toContain(i18n.t('workspace.activities.notOwner'));
    expect(button('Lưu')).toBeUndefined();
    expect(button('Hoàn thành')).toBeUndefined();
  });

  it('validates a new activity before sending it, with the default reminder prefilled', async () => {
    mockGets([]);
    await render(<ActivitiesPage />, '/activities?date=2026-12-18', '/activities');
    await waitFor(() => !!button('Thêm hoạt động') && !get.mock.calls.every((c) => c[0] !== 'settings/reminders'));
    await tick();
    await click(button('Thêm hoạt động'));
    await waitFor(() => dialogs().length > 0);
    const d = dialogs()[0];
    expect((d.querySelector('input[type="number"][max="10080"]') as HTMLInputElement).value).toBe('30');
    expect((d.querySelector('input[type="datetime-local"]') as HTMLInputElement).value).toBe('2026-12-18T09:00');
    await click(button('Lưu', d));
    expect(d.textContent).toContain(i18n.t('validation.required'));
    expect(post).not.toHaveBeenCalled();
  });

  it('opens the activity a reminder links to', async () => {
    mockGets([]);
    get.mockImplementation((path: string) => path === 'activities/11' ? Promise.resolve(activity()) : path === 'activities' || path === 'tasks' ? Promise.resolve(paged([])) : Promise.resolve({ value: { defaultActivityReminderMinutes: null } }));
    await render(<ActivitiesPage />, '/activities?date=2026-12-18&activity=11', '/activities');
    await waitFor(() => dialogs().length > 0);
    expect((dialogs()[0].querySelector('input[maxlength="300"]') as HTMLInputElement).value).toBe('Họp demo ABC');
  });
});

describe('NotificationsPage', () => {
  it('filters the history, toggles read state and marks the filtered set read', async () => {
    get.mockImplementation((path: string) => {
      if (path === 'notifications/types') return Promise.resolve([{ type: 'ACTIVITY_REMINDER', total: 3, unread: 2 }]);
      if (path === 'notifications/history') return Promise.resolve(paged([
        { id: 5, type: 'ACTIVITY_REMINDER', title: 'Sắp đến lịch: Họp', body: 'Lúc 10:00', isRead: true, createdAt: '2026-12-18T02:00:00Z', link: '/activities?date=2026-12-18&activity=1' },
      ]));
      return Promise.resolve([]);
    });
    post.mockResolvedValue({ updated: 2 });
    await render(<NotificationsPage />, '/notifications', '/notifications');
    await waitFor(() => body().textContent!.includes('Sắp đến lịch: Họp'));
    expect(body().textContent).toContain('Nhắc lịch hẹn');
    const typeSelect = [...body().querySelectorAll('select')].find((s) => s.textContent!.includes('Nhắc lịch hẹn (2/3)')) as HTMLSelectElement;
    await act(async () => { typeSelect.value = 'ACTIVITY_REMINDER'; typeSelect.dispatchEvent(new Event('change', { bubbles: true })); });
    await waitFor(() => get.mock.calls.some((c) => c[0] === 'notifications/history' && (c[1] as Record<string, unknown>).type === 'ACTIVITY_REMINDER'));

    await click(body().querySelector('[aria-label="Đánh dấu chưa đọc"]'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('notifications/5/unread');

    await click(button('Đánh dấu đã đọc theo bộ lọc'));
    await waitFor(() => post.mock.calls.length > 1);
    expect(post.mock.calls[1]).toEqual(['notifications/history/read-all', undefined, { query: { type: 'ACTIVITY_REMINDER', from: undefined, to: undefined, search: undefined } }]);
  });

  it('saves per-type delivery preferences', async () => {
    get.mockImplementation((path: string) => path === 'notifications/preferences'
      ? Promise.resolve([{ type: 'PAYMENT_DUE_SOON', group: 'SALES', inApp: true, email: false, isCustomized: false }, { type: 'LEAD_ASSIGNED', group: 'CRM', inApp: true, email: false, isCustomized: false }])
      : Promise.resolve(paged([])));
    put.mockImplementation((_p: string, b: unknown) => Promise.resolve(b));
    await render(<NotificationsPage />, '/notifications', '/notifications');
    await click(button('Cài đặt nhận thông báo'));
    await waitFor(() => !!body().querySelector('[data-testid="pref-PAYMENT_DUE_SOON"]'));
    expect(button('Lưu')!.disabled).toBe(true);
    const row = body().querySelector('[data-testid="pref-PAYMENT_DUE_SOON"]')!;
    await click(row.querySelectorAll('[role="switch"]')[1]);
    await click(button('Lưu'));
    await waitFor(() => put.mock.calls.length > 0);
    expect(put).toHaveBeenCalledWith('notifications/preferences', [
      { type: 'PAYMENT_DUE_SOON', inApp: true, email: true }, { type: 'LEAD_ASSIGNED', inApp: true, email: false },
    ]);
  });
});

const session = (o: Partial<Session> = {}): Session => ({
  id: 'a1b2', createdAt: '2026-12-10T01:00:00Z', lastUsedAt: '2026-12-18T01:00:00Z', expiresAt: '2026-12-25T01:00:00Z', ipAddress: '10.0.0.1',
  userAgent: 'Mozilla/5.0 (Windows NT 10.0) Chrome/120.0 Safari/537.36', isCurrent: true, ...o,
});

describe('sessions', () => {
  it('lists my sessions and signs out the other devices', async () => {
    get.mockResolvedValue([session(), session({ id: 'c3d4', isCurrent: false, userAgent: 'Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) Safari/604.1' })]);
    post.mockResolvedValue({ revoked: 1 });
    await render(<MySessionsCard />);
    await waitFor(() => body().textContent!.includes('Safari · iOS'));
    expect(get).toHaveBeenCalledWith('auth/sessions');
    expect(body().textContent).toContain('Phiên hiện tại');
    await click(button('Đăng xuất các thiết bị khác'));
    await click(button('Đăng xuất', dialogs()[0]));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('auth/sessions/revoke-others');
    expect(logout).not.toHaveBeenCalled();
  });

  it('signs this browser out when its own session is revoked', async () => {
    get.mockResolvedValue([session()]);
    del.mockResolvedValue(undefined);
    await render(<MySessionsCard />);
    await waitFor(() => !!body().querySelector('[aria-label="Đăng xuất"]'));
    await click(body().querySelector('[aria-label="Đăng xuất"]'));
    expect(dialogs()[0].textContent).toContain('Đây là phiên bạn đang dùng');
    await click(button('Đăng xuất', dialogs()[0]));
    await waitFor(() => logout.mock.calls.length > 0);
    expect(del).toHaveBeenCalledWith('auth/sessions/a1b2');
  });

  it("lets an administrator sign out all of a user's sessions", async () => {
    get.mockResolvedValue([session({ isCurrent: false })]);
    post.mockResolvedValue({ revoked: 1 });
    await render(<UserSessionsDialog user={{ id: 42, fullName: 'Trần B' }} onClose={() => undefined} />);
    await waitFor(() => body().textContent!.includes('Chrome · Windows'));
    expect(get).toHaveBeenCalledWith('users/42/sessions');
    await click(button('Đăng xuất tất cả phiên'));
    expect(dialogs().at(-1)!.textContent).toContain('Trần B');
    await click(button('Đăng xuất', dialogs().at(-1)!));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('users/42/sessions/revoke-all');
  });
});

describe('GlobalSearch', () => {
  it('shows grouped results from one search call and opens a hit', async () => {
    get.mockResolvedValue({
      query: 'abc', groups: [
        { key: 'leads', total: 0, items: [] },
        { key: 'contracts', total: 7, items: [{ id: 3, title: 'HĐ triển khai ABC', subtitle: 'HD-3 · ABC', status: 'SIGNED', link: '/contracts/3' }] },
        { key: 'tickets', total: 1, items: [{ id: 8, title: 'Lỗi đăng nhập', subtitle: 'TK-8', status: 'NEW', link: '/tickets/8' }] },
      ],
    });
    await render(<GlobalSearch />);
    const input = body().querySelector('input')!;
    await act(async () => { input.focus(); });
    await setValue(input, 'abc');
    await waitFor(() => !!body().querySelector('[data-testid="search-group-contracts"]'));
    expect(get.mock.calls[0].slice(0, 2)).toEqual(['search', { q: 'abc', limit: 5 }]);
    expect(body().querySelector('[data-testid="search-group-leads"]')).toBeNull();
    const contracts = body().querySelector('[data-testid="search-group-contracts"]')!;
    expect(contracts.textContent).toContain('Hợp đồng');
    expect(contracts.textContent).toContain('1/7');
    await click(button('Lỗi đăng nhậpTK-8 · ' + i18n.t('enums.ticketStatus.NEW')));
    expect(location).toBe('/tickets/8');
  });
});

const scoring: LeadScoringConfig = {
  weights: { industry_fit: 15, company_size: 15, software_need: 15, engagement: 10, request_intent: 15, budget: 10, decision_maker: 10, deployment_readiness: 10 },
  hotThreshold: 70, warmThreshold: 45, qualifiedThreshold: 45, needKeywords: ['erp', 'crm'], decisionTitles: ['giam doc'], conBaseIndustryKeywords: ['xay dung'], landCoreIndustryKeywords: ['bat dong san'],
};

describe('LeadScoringPage', () => {
  it('checks the weights add up to 100 before saving, previews and saves', async () => {
    get.mockResolvedValue({ config: scoring, defaults: scoring, isDefault: true });
    put.mockImplementation((_p: string, c: LeadScoringConfig) => Promise.resolve({ config: c, defaults: scoring, isDefault: false, updatedAt: '2026-12-18T01:00:00Z' }));
    post.mockResolvedValue({ score: 82, grade: 'HOT', qualification: 'QUALIFIED', priority: 'HIGH', reasons: [{ criterion: 'budget', points: 20, maxPoints: 20, explanation: 'Có ngân sách' }] });
    await render(<LeadScoringPage />);
    await waitFor(() => !!body().querySelector('[data-testid="weights-total"]'));
    expect(body().querySelector('[data-testid="weights-total"]')!.textContent).toBe('Tổng: 100/100');
    await setValue(body().querySelector('input[aria-label="budget"]') as HTMLInputElement, '20');
    expect(body().querySelector('[data-testid="weights-total"]')!.textContent).toBe('Tổng: 110/100');
    await click(button('Lưu'));
    expect(body().textContent).toContain('Tổng trọng số phải bằng 100');
    expect(put).not.toHaveBeenCalled();
    expect(button('Chấm thử')!.disabled).toBe(true);

    await setValue(body().querySelector('input[aria-label="engagement"]') as HTMLInputElement, '0');
    await click(button('Chấm thử'));
    await waitFor(() => !!body().querySelector('[data-testid="score-preview"]'));
    expect(post.mock.calls[0][0]).toBe('settings/lead-scoring/preview');
    expect((post.mock.calls[0][1] as { config: LeadScoringConfig }).config.weights).toMatchObject({ budget: 20, engagement: 0 });
    expect(body().querySelector('[data-testid="score-preview"]')!.textContent).toContain('Có ngân sách');

    await click(button('Lưu'));
    await waitFor(() => put.mock.calls.length > 0);
    expect(put.mock.calls[0][0]).toBe('settings/lead-scoring');
    expect((put.mock.calls[0][1] as LeadScoringConfig).weights.budget).toBe(20);
  });
});

describe('WorkspaceSettingsPage', () => {
  it('validates retention minimums and previews the purge', async () => {
    get.mockImplementation((path: string) => path === 'settings/reminders'
      ? Promise.resolve({ value: { paymentDueDays: [7, 3, 1], notifyAccountants: true, defaultActivityReminderMinutes: 15 } })
      : Promise.resolve({ value: { auditLogDays: 730, integrationLogDays: null, messageLogDays: 90, notificationDays: null, autoPurgeEnabled: false } }));
    post.mockResolvedValue({ dryRun: true, ranAt: '2026-12-18T01:00:00Z', total: 12, targets: [{ category: 'message', table: 'mkt.MessageDeliveryLogs', days: 90, cutoff: '2026-09-19T01:00:00Z', rows: 12 }] });
    put.mockImplementation((_p: string, v: unknown) => Promise.resolve({ value: v }));
    await render(<WorkspaceSettingsPage />);
    await waitFor(() => !!button('Xem trước số bản ghi'));
    const reminderDays = body().querySelector('input[placeholder="7, 3, 1"]') as HTMLInputElement;
    expect(reminderDays.value).toBe('7, 3, 1');

    await click(button('Xem trước số bản ghi'));
    await waitFor(() => !!body().querySelector('[data-testid="retention-result"]'));
    expect(post).toHaveBeenCalledWith('settings/retention/preview');
    expect(body().querySelector('[data-testid="retention-result"]')!.textContent).toContain('Sẽ xóa 12 bản ghi');

    const audit = body().querySelector('input[min="365"]') as HTMLInputElement;
    await setValue(audit, '100');
    const saveButtons = [...body().querySelectorAll('button[type="submit"]')] as HTMLButtonElement[];
    await click(saveButtons[1]);
    expect(body().textContent).toContain('Phải từ 365 đến 3650 ngày hoặc để trống');
    expect(put).not.toHaveBeenCalled();
    expect(button('Xem trước số bản ghi')!.disabled).toBe(true);

    await setValue(audit, '');
    await click(saveButtons[1]);
    await waitFor(() => put.mock.calls.length > 0);
    expect(put).toHaveBeenCalledWith('settings/retention', { auditLogDays: null, integrationLogDays: null, messageLogDays: 90, notificationDays: null, autoPurgeEnabled: false });
  });

  it('saves payment-due reminder days', async () => {
    get.mockImplementation((path: string) => path === 'settings/reminders'
      ? Promise.resolve({ value: { paymentDueDays: [7], notifyAccountants: true, defaultActivityReminderMinutes: null } })
      : Promise.resolve({ value: { auditLogDays: null, integrationLogDays: null, messageLogDays: null, notificationDays: null, autoPurgeEnabled: false } }));
    put.mockImplementation((_p: string, v: unknown) => Promise.resolve({ value: v }));
    await render(<WorkspaceSettingsPage />);
    await waitFor(() => !!body().querySelector('input[placeholder="7, 3, 1"]'));
    const days = body().querySelector('input[placeholder="7, 3, 1"]') as HTMLInputElement;
    await setValue(days, '1, 14, 99');
    const submit = [...body().querySelectorAll('button[type="submit"]')][0];
    await click(submit);
    expect(body().textContent).toContain('Tối đa 10 giá trị');
    await setValue(days, '1, 14');
    await click(submit);
    await waitFor(() => put.mock.calls.length > 0);
    expect(put).toHaveBeenCalledWith('settings/reminders', { paymentDueDays: [14, 1], notifyAccountants: true, defaultActivityReminderMinutes: null });
  });
});
