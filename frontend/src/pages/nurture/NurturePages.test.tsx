// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ApiError } from '@/lib/api';
import { ToastProvider } from '@/lib/toast';
import type { MergeCandidate, NurtureEnrollment, NurtureSequence, NurtureStats, NurtureTimeline, AssignmentRule } from '@/lib/nurture';
import type { Lead } from '@/types/models';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
const del = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: (...a: unknown[]) => del(...a) },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Marketing A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { NurtureSequencePage, NurtureSequencesPage } = await import('./NurturePages');
const { LeadMergeDialog, LeadNurturePanel, LeadEnrichmentCard } = await import('./LeadNurturePanels');
const { default: AssignmentRulesPage } = await import('./AssignmentRulesPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const sequence = (o: Partial<NurtureSequence> = {}): NurtureSequence => ({
  id: 4, name: 'Chăm sóc HrOnline', description: 'Lead đăng ký demo', language: 'vi', status: 'ACTIVE', autoEnroll: false, autoStatuses: [], autoMinScore: null, autoMaxScore: null,
  autoGrades: [], autoProductLines: [], exitOnReply: true, exitOnConverted: true, exitOnUnsubscribe: true, exitOnOpportunity: true, exitOnDisqualified: true,
  sendWindowStartHour: 8, sendWindowEndHour: 17, sendDays: '1111100', skipHolidays: true, activatedAt: '2026-12-10T02:00:00Z', ownerUserId: 7, ownerName: 'Marketing A',
  createdAt: '2026-12-01T02:00:00Z', allowedActions: ['pause', 'archive', 'enroll'], rowVersion: 'AAA=',
  steps: [
    { id: 11, sortOrder: 1, name: 'Giới thiệu', channel: 'EMAIL', templateId: 2, templateCode: 'NUR_1', templateName: 'Thư giới thiệu', templatePurpose: 'MARKETING', delayDays: 0, delayHours: 0 },
    { id: 12, sortOrder: 2, name: 'Nhắc demo', channel: 'SMS', templateId: 3, templateCode: 'NUR_2', templateName: 'SMS nhắc', templatePurpose: 'MARKETING', delayDays: 2, delayHours: 0 },
  ],
  ...o,
});
const enrollment = (o: Partial<NurtureEnrollment> = {}): NurtureEnrollment => ({
  id: 21, sequenceId: 4, sequenceName: 'Chăm sóc HrOnline', sequenceStatus: 'ACTIVE', leadId: 9, leadCode: 'LD-9', leadName: 'Lê Văn Cường', companyName: 'ACME',
  status: 'ACTIVE', source: 'MANUAL', nextStepId: 12, nextStepName: 'Nhắc demo', nextStepOrder: 2, nextStepChannel: 'SMS', nextDueAt: '2026-12-20T02:00:00Z',
  stepsSent: 1, stepCount: 2, lastSentAt: '2026-12-18T02:00:00Z', repliedAt: null, exitReason: null, exitNote: null, exitedAt: null, completedAt: null,
  enrolledAt: '2026-12-18T01:00:00Z', enrolledBy: 7, ...o,
});

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element, url = '/', path = '/') => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path={path} element={el} /><Route path="*" element={<div data-testid="elsewhere" />} /></Routes>
        </MemoryRouter>
      </ToastProvider></QueryClientProvider>,
    );
  });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 2000)}`); await tick(); }
};
const button = (text: string, scope: ParentNode = body()) => [...scope.querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const dialog = () => [...body().querySelectorAll('[role="dialog"]')].pop() as HTMLElement | undefined;

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['nurture.view', 'nurture.manage', 'nurture.enroll', 'leads.view', 'leads.update', 'leads.merge']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset(); del.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('Nurture sequences', () => {
  it('lists sequences with their counters and hides "create" without nurture.manage', async () => {
    perms.delete('nurture.manage');
    get.mockResolvedValue({ items: [{ id: 4, name: 'Chăm sóc HrOnline', description: null, status: 'ACTIVE', autoEnroll: true, stepCount: 2, activeCount: 5, completedCount: 3, exitedCount: 1, sentCount: 12, ownerUserId: 7, ownerName: 'Marketing A', activatedAt: null, createdAt: '2026-12-01T00:00:00Z' }], total: 1, page: 1, pageSize: 20 });
    await render(<NurtureSequencesPage />);
    await waitFor(() => body().textContent!.includes('Chăm sóc HrOnline'));
    expect(get.mock.calls[0][0]).toBe('marketing/nurture-sequences');
    expect(body().textContent).toContain('Đang chạy');
    expect(body().textContent).toContain('Tự động ghi danh');
    expect(button('Tạo chuỗi chăm sóc')).toBeUndefined();
  });

  it('validates a new sequence client-side and posts the trimmed body', async () => {
    post.mockResolvedValue(sequence({ id: 77, status: 'DRAFT', steps: [], allowedActions: ['edit', 'delete', 'activate', 'archive'] }));
    await render(<NurtureSequencePage />, '/marketing/nurture/new', '/marketing/nurture/:id');
    await waitFor(() => !!button('Lưu'));
    await click(button('Lưu'));
    expect(post).not.toHaveBeenCalled();
    expect(body().textContent).toContain('Trường này là bắt buộc');
    const name = body().querySelector('input[maxlength="200"]') as HTMLInputElement;
    await setValue(name, '  Chuỗi LandCore  ');
    // Saturday on, then the window becomes invalid
    await click(button('T7'));
    const hours = body().querySelectorAll('input[type="number"][max="23"]');
    await setValue(hours[0] as HTMLInputElement, '18');
    await click(button('Lưu'));
    expect(post).not.toHaveBeenCalled();
    expect(body().textContent).toContain('Khung giờ không hợp lệ');
    await setValue(hours[0] as HTMLInputElement, '8');
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length === 1);
    const [path, sent] = post.mock.calls[0];
    expect(path).toBe('marketing/nurture-sequences');
    expect(sent).toMatchObject({ name: 'Chuỗi LandCore', sendDays: '1111110', sendWindowStartHour: 8, sendWindowEndHour: 17, steps: [], rowVersion: null });
    await waitFor(() => !!body().querySelector('[data-testid="elsewhere"]') || get.mock.calls.some((c) => c[0] === 'marketing/nurture-sequences/77'));
  });

  it('shows an active sequence read-only, pauses it and renders per-step stats', async () => {
    const stats: NurtureStats = { active: 5, completed: 3, exited: 2, exitReasons: [{ reason: 'REPLIED', count: 2 }], steps: [
      { stepId: 11, sortOrder: 1, name: 'Giới thiệu', channel: 'EMAIL', isDeleted: false, sent: 8, skipped: 1, failed: 0, opened: 4, clicked: 2, replied: 1, pending: 0 },
    ] };
    get.mockImplementation((path: string) => Promise.resolve(path.endsWith('/stats') ? stats : sequence()));
    post.mockResolvedValue(sequence({ status: 'PAUSED', allowedActions: ['edit', 'activate', 'archive', 'enroll'] }));
    await render(<NurtureSequencePage />, '/marketing/nurture/4', '/marketing/nurture/:id');
    await waitFor(() => body().textContent!.includes('tạm dừng để sửa'));
    expect(button('Lưu')).toBeUndefined();
    expect((body().querySelector('[data-testid="nurture-steps"] input') as HTMLInputElement).disabled).toBe(true);
    expect(body().textContent).toContain('D+2');
    await click(button('Tạm dừng'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][0]).toBe('marketing/nurture-sequences/4/pause');
    await click(button('Thống kê'));
    await waitFor(() => !!body().querySelector('[data-testid="nurture-stats"]'));
    const stat = body().querySelector('[data-testid="nurture-stats"]')!.textContent!;
    expect(stat).toContain('50%'); // 4 opened / 8 sent
    expect(stat).toContain('25%'); // 2 clicked / 8 sent
    expect(stat).toContain('Lead phản hồi');
  });

  it('shows a 422 error code from the server as a translated toast', async () => {
    get.mockResolvedValue(sequence({ status: 'DRAFT', steps: [], allowedActions: ['edit', 'delete', 'activate', 'archive'] }));
    post.mockRejectedValueOnce(new ApiError(422, { title: 'x', status: 422, code: 'nurture_no_steps' } as never));
    await render(<NurtureSequencePage />, '/marketing/nurture/4', '/marketing/nurture/:id');
    await waitFor(() => !!button('Kích hoạt'));
    await click(button('Kích hoạt'));
    await click(button('Xác nhận', dialog()!));
    await waitFor(() => body().textContent!.includes('Chuỗi chăm sóc cần ít nhất một bước.'));
  });
});

describe('Lead detail panels', () => {
  it('lists enrollments, opens the timeline and records a reply', async () => {
    const timeline: NurtureTimeline = {
      enrollment: enrollment(),
      events: [
        { id: 1, eventType: 'ENROLLED', stepId: null, stepName: null, stepOrder: null, detail: 'MANUAL', userId: 7, userName: 'Marketing A', occurredAt: '2026-12-18T01:00:00Z' },
        { id: 2, eventType: 'STEP_SENT', stepId: 11, stepName: 'Giới thiệu', stepOrder: 1, detail: null, userId: null, userName: null, occurredAt: '2026-12-18T02:00:00Z' },
        { id: 3, eventType: 'CLICKED', stepId: 11, stepName: 'Giới thiệu', stepOrder: 1, detail: 'https://hronline.vn/demo', userId: null, userName: null, occurredAt: '2026-12-18T03:00:00Z' },
      ],
      runs: [{ id: 5, stepId: 11, stepOrder: 1, stepName: 'Giới thiệu', channel: 'EMAIL', recipient: 'cuong@acme.vn', status: 'SENT', skipReason: null, error: null, deliveryLogId: 3, processedAt: '2026-12-18T02:00:00Z', firstOpenedAt: null, openCount: 1, firstClickedAt: null, clickCount: 1, repliedAt: null }],
    };
    get.mockImplementation((path: string) => Promise.resolve(path === 'leads/9/nurture' ? [enrollment()] : timeline));
    post.mockResolvedValue(enrollment({ status: 'EXITED', exitReason: 'REPLIED' }));
    await render(<LeadNurturePanel leadId={9} />);
    await waitFor(() => !!body().querySelector('[data-testid="lead-nurture"]'));
    expect(body().textContent).toContain('Đã gửi 1/2 bước');
    await click(body().querySelector('[data-testid="lead-nurture"] button'));
    await waitFor(() => !!body().querySelector('[data-testid="nurture-timeline"]'));
    const tl = body().querySelector('[data-testid="nurture-timeline"]')!.textContent!;
    expect(tl).toContain('Nhấp liên kết');
    expect(tl).toContain('cuong@acme.vn');
    await click(button('Đánh dấu đã phản hồi'));
    await setValue(dialog()!.querySelector('textarea')!, 'Khách gọi lại');
    await click(button('Xác nhận', dialog()!));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0]).toEqual(['marketing/nurture-enrollments/21/replied', { note: 'Khách gọi lại' }]);
  });

  it('hides the enroll button without nurture.enroll and shows the enrichment log', async () => {
    perms.delete('nurture.enroll');
    get.mockImplementation((path: string) => Promise.resolve(path.endsWith('/enrichment')
      ? [{ id: 1, step: 'ASSIGNMENT', field: 'OwnerUserId', oldValue: 'RULE', newValue: 'Trần Bình', detail: "Rule 'Miền Bắc'", refEntityType: 'RULE', refEntityId: 2, refLabel: 'Miền Bắc', createdAt: '2026-12-18T01:00:00Z', createdBy: null },
        { id: 2, step: 'MATCH_CUSTOMER', field: 'CustomerId', oldValue: null, newValue: 'ACME', detail: null, refEntityType: 'CUSTOMER', refEntityId: 5, refLabel: 'ACME', createdAt: '2026-12-18T01:00:00Z', createdBy: null }]
      : []));
    await render(<><LeadNurturePanel leadId={9} /><LeadEnrichmentCard leadId={9} /></>);
    await waitFor(() => !!body().querySelector('[data-testid="lead-enrichment"]'));
    const log = body().querySelector('[data-testid="lead-enrichment"]')!;
    expect(log.textContent).toContain('Theo quy tắc phân công → Trần Bình');
    expect(log.querySelector('a[href="/customers/5"]')).not.toBeNull();
    expect(button('Ghi danh')).toBeUndefined();
  });

  it('compares a duplicate and merges with the chosen field values', async () => {
    const lead = { id: 9, code: 'LD-9', fullName: 'Lê Văn Cường', phone: '0901234567', email: null, companyName: 'ACME', status: 'NEW' } as unknown as Lead;
    const cand: MergeCandidate = { id: 12, code: 'LD-12', fullName: 'Lê Văn Cường', phone: '0912345678', email: 'cuong@acme.vn', companyName: 'ACME', taxCode: null, status: 'NEW', score: 40, grade: 'COLD',
      ownerUserId: 7, ownerName: 'Sales A', createdAt: '2026-12-17T00:00:00Z', reasons: ['COMPANY_NAME', 'PHONE'], confidence: 65, mergeable: true,
      fields: { fullName: 'Lê Văn Cường', phone: '0912345678', email: 'cuong@acme.vn', companyName: 'ACME' } };
    get.mockResolvedValue([cand]);
    post.mockResolvedValue({ targetLeadId: 9, sourceLeadId: 12, activitiesMoved: 2, tasksMoved: 1, filesMoved: 0, opportunitiesMoved: 0, fieldsUpdated: ['email', 'phone'] });
    await render(<LeadMergeDialog open onClose={() => undefined} lead={lead} />);
    await waitFor(() => !!body().querySelector('[data-testid="merge-candidates"]'));
    expect(body().textContent).toContain('Độ tin cậy 65%');
    expect(body().textContent).toContain('Trùng số điện thoại');
    await click(button('So sánh & gộp'));
    const cmp = body().querySelector('[data-testid="merge-compare"]')!;
    expect(cmp.textContent).toContain('sẽ bổ sung'); // email only on the duplicate
    const radios = [...cmp.querySelectorAll('input[name="f-phone"]')] as HTMLInputElement[];
    await click(radios[1]);
    await click(button('Gộp'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0]).toEqual(['leads/9/merge', { sourceLeadId: 12, takeFromSource: ['phone'] }]);
    await waitFor(() => !!body().querySelector('[data-testid="merge-result"]'));
    expect(body().textContent).toContain('Đã chuyển 2 hoạt động, 1 công việc');
  });
});

describe('Assignment rules', () => {
  it('lists rules, requires members and previews the decision', async () => {
    const rule: AssignmentRule = { id: 2, name: 'Miền Bắc', priority: 10, isActive: true, productLines: ['HRONLINE'], provinces: ['Hà Nội'], sourceChannels: [], sourceWebsites: [],
      method: 'ROUND_ROBIN', lastAssignedUserId: 3, assignedCount: 4, lastAssignedAt: null, members: [{ userId: 3, fullName: 'Trần Bình', isActive: true }], rowVersion: 'AA=' };
    get.mockResolvedValue([rule]);
    post.mockResolvedValue({ matched: true, ruleId: 2, ownerUserId: 3, ownerName: 'Trần Bình', detail: 'Rule' });
    await render(<AssignmentRulesPage />);
    await waitFor(() => body().textContent!.includes('Miền Bắc'));
    expect(body().textContent).toContain('Xoay vòng');
    await click(button('Tạo quy tắc'));
    await setValue(dialog()!.querySelector('input[maxlength="200"]') as HTMLInputElement, 'Miền Nam');
    await click(button('Lưu', dialog()!));
    expect(post).not.toHaveBeenCalled();
    expect(dialog()!.textContent).toContain('Chọn ít nhất một nhân viên');
    await click(button('Hủy', dialog()!));
    await click(button('Thử'));
    await waitFor(() => !!body().querySelector('[data-testid="rule-preview"]'));
    expect(post.mock.calls[0][0]).toBe('lead-assignment-rules/test');
    expect(body().querySelector('[data-testid="rule-preview"]')!.textContent).toContain('Trần Bình');
  });
});
