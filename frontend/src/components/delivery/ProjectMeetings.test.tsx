// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import { splitMeetings, validateMeeting } from '@/lib/meetings';
import type { CustomerTraining, MeetingInput, PortalMeeting, ProjectMeeting } from '@/types/meetings';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: vi.fn(), download: vi.fn(() => Promise.resolve()) },
}));
let perms = new Set<string>();
let userId = 5;
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: userId, fullName: 'PM' }, can: (p: string | { anyOf: string[] }) => (typeof p === 'string' ? perms.has(p) : p.anyOf.some((x) => perms.has(x))) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { ProjectMeetingsPanel } = await import('./ProjectMeetingsPanel');
const { PortalProjectMeetings, PortalUpcomingMeetingsCard } = await import('./PortalMeetings');
const { CustomerTrainingHistory } = await import('./CustomerTrainingHistory');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const future = new Date(Date.now() + 3 * 86_400_000).toISOString();
const futureEnd = new Date(Date.now() + 3 * 86_400_000 + 7_200_000).toISOString();
const meeting = (o: Partial<ProjectMeeting> = {}): ProjectMeeting => ({
  id: 11, projectId: 3, meetingType: 'MEETING', title: 'Họp khảo sát', agenda: 'Quy trình chấm công', startAt: future, endAt: futureEnd,
  location: 'Phòng họp A', onlineUrl: 'https://meet.example.com/x', status: 'SCHEDULED', isCustomerVisible: true, minutes: null, minutesFileId: null,
  minutesFileName: null, completedAt: null, completedByName: null, cancelReason: null, cancelledAt: null, cancelledByName: null,
  createdAt: '2026-12-01T01:00:00Z', createdByName: 'PM', rowVersion: 'AAAB',
  staffAttendees: [{ meetingId: 11, userId: 7, fullName: 'Tư vấn B' }], customerAttendees: [{ meetingId: 11, contactId: 21, fullName: 'Trần Thị Lan' }], ...o,
});
const members = [{ userId: 5, fullName: 'PM', projectRole: 'PM', allocationPercent: 100 }, { userId: 7, fullName: 'Tư vấn B', projectRole: 'CONSULTANT', allocationPercent: 50 }];

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(<QueryClientProvider client={qc}><ToastProvider><MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>{el}</MemoryRouter></ToastProvider></QueryClientProvider>);
  });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 1500)}`); await tick(); }
};
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text || b.getAttribute('aria-label') === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: Element | null, value: string) => {
  if (!el) throw new Error('missing input');
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : el instanceof HTMLSelectElement ? HTMLSelectElement.prototype : HTMLInputElement.prototype;
  await act(async () => {
    Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value);
    el.dispatchEvent(new Event(el instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }));
  });
};
const dialog = () => body().querySelector('[role="dialog"]') as HTMLElement | null;

const routeGet = (routes: Record<string, unknown>) => get.mockImplementation((path: string) => {
  if (path in routes) return Promise.resolve(routes[path]);
  return Promise.reject(new Error(`unexpected GET ${path}`));
});

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['projects.view', 'customers.view']);
  userId = 5;
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('meeting helpers', () => {
  const input = (o: Partial<MeetingInput> = {}): MeetingInput => ({
    meetingType: 'MEETING', title: 'Họp', agenda: null, startAt: '2026-12-20T02:00:00.000Z', endAt: '2026-12-20T03:00:00.000Z', location: 'A', onlineUrl: null,
    isCustomerVisible: true, staffUserIds: [], contactIds: [], ...o,
  });
  it('validates end after start, a place or link, and http(s) links', () => {
    expect(validateMeeting(input())).toEqual({});
    expect(validateMeeting(input({ endAt: '2026-12-20T02:00:00.000Z' })).endAt).toBe('projectMeetings.validation.endAfterStart');
    expect(validateMeeting(input({ location: ' ', onlineUrl: null })).location).toBe('projectMeetings.validation.where');
    expect(validateMeeting(input({ onlineUrl: 'javascript:alert(1)' })).onlineUrl).toBe('projectMeetings.validation.link');
    expect(validateMeeting(input({ location: null, onlineUrl: 'https://meet.example.com/abc' }))).toEqual({});
  });
  it('splits upcoming (soonest first) from past and cancelled meetings', () => {
    const now = new Date('2026-12-18T00:00:00Z');
    const rows = [
      { id: 1, status: 'SCHEDULED' as const, startAt: '2026-12-25T01:00:00', endAt: '2026-12-25T02:00:00' },
      { id: 2, status: 'SCHEDULED' as const, startAt: '2026-12-19T01:00:00', endAt: '2026-12-19T02:00:00' },
      { id: 3, status: 'CANCELLED' as const, startAt: '2026-12-26T01:00:00', endAt: '2026-12-26T02:00:00' },
      { id: 4, status: 'DONE' as const, startAt: '2026-12-10T01:00:00', endAt: '2026-12-10T02:00:00' },
    ];
    const { upcoming, past } = splitMeetings(rows, now);
    expect(upcoming.map((x) => x.id)).toEqual([2, 1]);
    expect(past.map((x) => x.id)).toEqual([3, 4]);
  });
});

describe('ProjectMeetingsPanel', () => {
  it('lets the project manager schedule a meeting with Vietnam times converted to UTC and validates the link', async () => {
    routeGet({ 'projects/3/meetings': [], contacts: { items: [{ id: 21, fullName: 'Trần Thị Lan', title: 'Trưởng phòng nhân sự' }], total: 1 } });
    post.mockResolvedValue(meeting());
    await render(<ProjectMeetingsPanel projectId={3} customerId={9} projectManagerId={5} members={members} />);
    await waitFor(() => !!body().textContent?.includes('Chưa có lịch họp hoặc đào tạo.'));
    await click(button('Lên lịch'));
    await waitFor(() => !!dialog()?.textContent?.includes('Trần Thị Lan'));
    const d = dialog()!;
    await setValue(d.querySelector('select[name="meetingType"]'), 'TRAINING');
    await setValue(d.querySelector('input[name="title"]'), 'Đào tạo tính lương');
    await setValue(d.querySelector('input[name="startAt"]'), '2026-12-22T09:00');
    await setValue(d.querySelector('input[name="endAt"]'), '2026-12-22T11:30');
    await setValue(d.querySelector('input[name="onlineUrl"]'), 'ftp://files.example.com');
    await click(button('Lưu'));
    expect(post).not.toHaveBeenCalled();
    expect(d.textContent).toContain('Link phải bắt đầu bằng http:// hoặc https://');
    await setValue(d.querySelector('input[name="onlineUrl"]'), 'https://meet.example.com/abc');
    const checks = [...d.querySelectorAll('input[type="checkbox"]')] as HTMLInputElement[];
    await click(checks.find((c) => c.parentElement?.textContent === 'Tư vấn B'));
    await click(checks.find((c) => c.parentElement?.textContent?.startsWith('Trần Thị Lan')));
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('projects/3/meetings', expect.objectContaining({
      meetingType: 'TRAINING', title: 'Đào tạo tính lương', startAt: '2026-12-22T02:00:00.000Z', endAt: '2026-12-22T04:30:00.000Z',
      onlineUrl: 'https://meet.example.com/abc', location: null, isCustomerVisible: true, staffUserIds: [7], contactIds: [21],
    }));
  });

  it('completes a meeting only with minutes and sends attendance; cancelling needs a reason', async () => {
    perms = new Set(['projects.view', 'projects.manage']);
    userId = 99;
    routeGet({ 'projects/3/meetings': [meeting({ startAt: '2026-12-01T02:00:00Z', endAt: future }), meeting({ id: 12, title: 'Họp cũ', status: 'DONE', minutes: 'Đã chốt phạm vi', startAt: '2026-11-01T02:00:00Z', endAt: '2026-11-01T03:00:00Z' })] });
    post.mockResolvedValue({});
    await render(<ProjectMeetingsPanel projectId={3} customerId={9} projectManagerId={5} members={members} />);
    await waitFor(() => !!body().querySelector('[data-testid="meeting-11"]'));
    expect(body().querySelector('[data-testid="meeting-12"]')!.textContent).toContain('Đã chốt phạm vi');
    expect(body().querySelector('[data-testid="meeting-12"] button[aria-label="Hủy lịch"]')).toBeNull();

    await click(body().querySelector('[data-testid="meeting-11"] button[aria-label="Ghi biên bản & hoàn thành"]'));
    const d = dialog()!;
    await click([...d.querySelectorAll('button')].find((b) => b.textContent === 'Ghi biên bản & hoàn thành'));
    expect(post).not.toHaveBeenCalled();
    expect(d.textContent).toContain('Trường này là bắt buộc');
    const checks = [...d.querySelectorAll('input[type="checkbox"]')] as HTMLInputElement[];
    await click(checks.find((c) => c.parentElement?.textContent === 'Trần Thị Lan'));   // absent
    await setValue(d.querySelector('textarea[name="minutes"]'), 'Thống nhất quy trình chấm công');
    await click([...d.querySelectorAll('button')].find((b) => b.textContent === 'Ghi biên bản & hoàn thành'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('projects/3/meetings/11/complete', {
      minutes: 'Thống nhất quy trình chấm công', minutesFileId: null, attendedUserIds: [7], attendedContactIds: [], rowVersion: 'AAAB',
    });

    post.mockClear();
    await waitFor(() => !dialog());
    await click(body().querySelector('[data-testid="meeting-11"] button[aria-label="Hủy lịch"]'));
    await setValue(dialog()!.querySelector('textarea'), 'Khách dời lịch');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent === 'Xác nhận'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('projects/3/meetings/11/cancel', { reason: 'Khách dời lịch', rowVersion: 'AAAB' });
  });

  it('hides scheduling actions from members who are neither PM nor project managers', async () => {
    userId = 7;
    routeGet({ 'projects/3/meetings': [meeting()] });
    await render(<ProjectMeetingsPanel projectId={3} customerId={9} projectManagerId={5} members={members} />);
    await waitFor(() => !!body().querySelector('[data-testid="meeting-11"]'));
    expect(button('Lên lịch')).toBeUndefined();
    expect(body().querySelector('button[aria-label="Hủy lịch"]')).toBeNull();
  });
});

describe('portal and customer views', () => {
  const pm = (o: Partial<PortalMeeting> = {}): PortalMeeting => ({
    id: 31, projectId: 3, projectCode: 'DA000003', projectName: 'Triển khai HrOnline', meetingType: 'TRAINING', title: 'Đào tạo chấm công', agenda: null,
    startAt: future, endAt: futureEnd, location: 'Phòng đào tạo', onlineUrl: null, status: 'SCHEDULED', minutes: null, minutesFileId: null, minutesFileName: null,
    staffAttendees: ['Tư vấn B'], customerAttendees: ['Trần Thị Lan'], ...o,
  });

  it('shows the project schedule and minutes on the portal tab', async () => {
    routeGet({ 'portal/projects/3/meetings': [pm(), pm({ id: 32, title: 'Họp kick-off', meetingType: 'MEETING', status: 'DONE', minutes: 'Biên bản kick-off', minutesFileId: 8, minutesFileName: 'bien-ban.pdf', startAt: '2026-11-02T02:00:00Z', endAt: '2026-11-02T03:00:00Z' })] });
    await render(<PortalProjectMeetings projectId={3} />);
    await waitFor(() => !!body().querySelector('[data-testid="portal-meeting-32"]'));
    expect(body().textContent).toContain('Sắp diễn ra');
    expect(body().querySelector('[data-testid="portal-meeting-31"]')!.textContent).toContain('Trần Thị Lan');
    expect(body().querySelector('[data-testid="portal-meeting-32"]')!.textContent).toContain('Biên bản kick-off');
    expect(body().querySelector('[data-testid="portal-meeting-32"]')!.textContent).toContain('bien-ban.pdf');
  });

  it('lists upcoming meetings on the portal dashboard card', async () => {
    routeGet({ 'portal/meetings/upcoming': [pm()] });
    await render(<PortalUpcomingMeetingsCard />);
    await waitFor(() => !!body().querySelector('[data-testid="portal-meeting-31"]'));
    expect(body().textContent).toContain('Lịch họp & đào tạo sắp tới');
    expect(body().querySelector('a[href="/portal/projects/3?tab=meetings"]')).not.toBeNull();
  });

  it('shows an empty upcoming card', async () => {
    routeGet({ 'portal/meetings/upcoming': [] });
    await render(<PortalUpcomingMeetingsCard />);
    await waitFor(() => !!body().textContent?.includes('Không có lịch họp hay đào tạo sắp tới.'));
  });

  it('shows the customer training history with attendance', async () => {
    perms = new Set(['customers.view']);
    const tr: CustomerTraining = {
      id: 41, projectId: 3, projectCode: 'DA000003', projectName: 'Triển khai HrOnline', title: 'Đào tạo tính lương', startAt: '2026-12-01T02:00:00Z',
      endAt: '2026-12-01T05:00:00Z', location: null, minutes: 'Công thức thuế TNCN', minutesFileId: null, minutesFileName: null, completedAt: '2026-12-01T06:00:00Z',
      trainers: [{ meetingId: 41, userId: 7, fullName: 'Tư vấn B', attended: true }],
      trainees: [{ meetingId: 41, contactId: 21, fullName: 'Trần Thị Lan', attended: true }, { meetingId: 41, contactId: 22, fullName: 'Phạm Văn Minh', attended: false }],
    };
    routeGet({ 'customers/9/trainings': [tr] });
    await render(<CustomerTrainingHistory customerId={9} />);
    await waitFor(() => !!body().textContent?.includes('Đào tạo tính lương'));
    expect(body().textContent).toContain('1/2 có mặt');
    expect(body().textContent).toContain('Tư vấn B');
    expect(body().querySelector('a[href="/projects/3?tab=meetings"]')).toBeNull();   // no projects.view → plain code
  });
});
