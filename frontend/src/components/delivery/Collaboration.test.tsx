// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ApiError } from '@/lib/api';
import { ToastProvider } from '@/lib/toast';
import type { Comment } from '@/types/delivery';

const get = vi.fn();
const post = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: vi.fn(), del: vi.fn(), download: vi.fn().mockResolvedValue(undefined) },
}));
vi.mock('@/lib/auth', () => ({ useAuth: () => ({ user: { id: 50, fullName: 'Khách A' }, can: () => true }), useCan: () => () => true }));
const { activeMention } = await import('./MentionTextarea');
const { mentionsInBody } = await import('./collaboration');
const { ProjectDiscussion } = await import('./ProjectDiscussion');
const { TicketDiscussion, TicketEvidence } = await import('./TicketDiscussion');
const { TicketFormDialog } = await import('@/pages/support/TicketForm');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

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
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 2000)}`); await tick(); }
};
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const chooseFiles = async (input: HTMLInputElement, files: File[]) => {
  Object.defineProperty(input, 'files', { value: files, configurable: true });
  await act(async () => { input.dispatchEvent(new Event('change', { bubbles: true })); });
};
const formField = (fd: FormData, k: string) => fd.get(k);

const comment = (o: Partial<Comment> = {}): Comment => ({
  id: 1, body: 'Kính gửi @Nguyễn Văn PM, lịch khảo sát thứ Hai', authorName: 'Trần Khách', authorType: 'CUSTOMER', createdAt: '2026-12-10T02:00:00Z',
  mentionUserIdsCsv: '11', attachmentsJson: JSON.stringify([{ Id: 501, FileName: 'man-hinh.png', ContentType: 'image/png', SizeBytes: 2048, ScanStatus: 'CLEAN' }]), ...o,
});
const people = [{ userId: 11, fullName: 'Nguyễn Văn PM', role: 'PM' }, { userId: 12, fullName: 'Lê Tư Vấn', role: 'CONSULTANT' }];

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('mention helpers', () => {
  it('detects the @query before the caret and keeps only mentions still in the text', () => {
    expect(activeMention('Chào @Ngu', 9)).toEqual({ start: 5, query: 'Ngu' });
    expect(activeMention('email a@b', 9)).toBeNull();
    expect(activeMention('@', 1)).toEqual({ start: 0, query: '' });
    expect(mentionsInBody('Nhờ @Lê Tư Vấn xem', people)).toEqual([12]);
    expect(mentionsInBody('đã xoá tên', people)).toEqual([]);
  });
});

describe('ProjectDiscussion', () => {
  it('lists attachments, mentions a team member and uploads the chosen files to the new comment (task discussion)', async () => {
    get.mockImplementation((path: string) => Promise.resolve(path.endsWith('/mentionable') ? people : [comment()]));
    post.mockImplementation((path: string) => Promise.resolve(path === 'files' ? { id: 777 } : { id: 99 }));
    await render(<ProjectDiscussion base="portal/projects/5" queryKey={['portal', 'projects', 5]} taskId={3} />);
    await waitFor(() => body().textContent!.includes('man-hinh.png'));
    expect(get).toHaveBeenCalledWith('portal/projects/5/comments', { taskId: 3 });
    // the mentioned name is highlighted
    expect([...body().querySelectorAll('span')].some((s) => s.textContent === '@Nguyễn Văn PM')).toBe(true);
    // no internal option on the portal
    expect(body().textContent).not.toContain('Ghi chú nội bộ');

    const ta = body().querySelector('textarea') as HTMLTextAreaElement;
    await setValue(ta, 'Nhờ @le');
    await waitFor(() => !!body().querySelector('[role="listbox"]'));
    const option = [...body().querySelectorAll('[role="option"] button')].find((b) => b.textContent!.includes('Lê Tư Vấn'))!;
    expect(option.textContent).toContain('Tư vấn');
    await act(async () => { option.dispatchEvent(new MouseEvent('mousedown', { bubbles: true })); });
    expect(ta.value).toBe('Nhờ @Lê Tư Vấn ');
    await setValue(ta, 'Nhờ @Lê Tư Vấn kiểm tra ảnh lỗi');
    const shot = new File([new Uint8Array([0x89, 0x50, 0x4e, 0x47])], 'loi.png', { type: 'image/png' });
    await chooseFiles(body().querySelector('[data-testid="comment-file-input"]') as HTMLInputElement, [shot]);
    expect(body().textContent).toContain('loi.png');
    await click(button('Gửi'));
    await waitFor(() => post.mock.calls.length === 2);
    expect(post.mock.calls[0]).toEqual(['portal/projects/5/comments', { body: 'Nhờ @Lê Tư Vấn kiểm tra ảnh lỗi', isInternal: false, parentId: null, taskId: 3, mentionUserIds: [12] }]);
    const [path, fd] = post.mock.calls[1] as [string, FormData];
    expect(path).toBe('files');
    expect(formField(fd, 'entityType')).toBe('PROJECT_COMMENT');
    expect(formField(fd, 'entityId')).toBe('99');
    expect((formField(fd, 'file') as File).name).toBe('loi.png');
    await waitFor(() => (body().querySelector('textarea') as HTMLTextAreaElement).value === '');
  });

  it('offers internal notes to staff', async () => {
    get.mockImplementation((path: string) => Promise.resolve(path.endsWith('/mentionable') ? people : [comment({ isInternal: true, attachmentsJson: null })]));
    post.mockResolvedValue({ id: 5 });
    await render(<ProjectDiscussion base="projects/5" queryKey={['projects', 5]} allowInternal />);
    await waitFor(() => body().textContent!.includes('Ghi chú nội bộ'));
    await setValue(body().querySelector('textarea') as HTMLTextAreaElement, 'Nội bộ');
    await click(body().querySelector('input[type="checkbox"]'));
    await click(button('Gửi'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][1]).toMatchObject({ isInternal: true, mentionUserIds: null, taskId: null });
  });
});

describe('Ticket collaboration', () => {
  it('reports a refused (infected) attachment but keeps the comment', async () => {
    get.mockResolvedValue([{ userId: 21, fullName: 'Hỗ trợ viên', role: 'ASSIGNEE' }]);
    post.mockImplementation((path: string) => (path === 'files'
      ? Promise.reject(new ApiError(422, { title: 'infected', status: 422, code: 'file_infected' } as never))
      : Promise.resolve({ id: 70 })));
    await render(<TicketDiscussion base="portal/tickets/8" comments={[]} invalidate={[['portal']]} />);
    await waitFor(() => get.mock.calls.length > 0);
    expect(get).toHaveBeenCalledWith('portal/tickets/8/mentionable');
    await setValue(body().querySelector('textarea') as HTMLTextAreaElement, 'Video lỗi');
    await chooseFiles(body().querySelector('[data-testid="comment-file-input"]') as HTMLInputElement, [new File(['x'], 'virus.txt', { type: 'text/plain' })]);
    await click(button('Gửi'));
    await waitFor(() => body().textContent!.includes('Không tải lên được virus.txt'));
    expect(post.mock.calls[0][0]).toBe('portal/tickets/8/comments');
    expect((post.mock.calls[1][1] as FormData).get('entityType')).toBe('TICKET_COMMENT');
    expect(body().textContent).toContain('mã độc');
  });

  it('lists the ticket evidence the customer can see and uploads more', async () => {
    get.mockResolvedValue([{ id: 9, entityType: 'TICKET', entityId: 8, fileName: 'man-hinh-loi.png', contentType: 'image/png', sizeBytes: 1024, scanStatus: 'CLEAN', createdAt: '2026-12-10T02:00:00Z' }]);
    post.mockResolvedValue({ id: 10 });
    await render(<TicketEvidence ticketId={8} canUpload />);
    await waitFor(() => body().textContent!.includes('man-hinh-loi.png'));
    expect(get).toHaveBeenCalledWith('files', { entityType: 'TICKET', entityId: 8 });
    await chooseFiles(body().querySelector('[data-testid="evidence-input"]') as HTMLInputElement, [new File(['v'], 'thao-tac.mp4', { type: 'video/mp4' })]);
    await waitFor(() => post.mock.calls.length === 1);
    expect((post.mock.calls[0][1] as FormData).get('entityId')).toBe('8');
  });

  it('attaches evidence when a customer files a ticket', async () => {
    get.mockResolvedValue({ projects: [], contracts: [] });
    post.mockImplementation((path: string) => Promise.resolve(path === 'files' ? { id: 1 } : { ticket: { id: 44 }, comments: [], history: [], changeRequests: [] }));
    await render(<TicketFormDialog portal open onClose={() => undefined} />);
    const dlg = () => body().querySelector('[role="dialog"]') as HTMLElement;
    await waitFor(() => !!dlg());
    await setValue(dlg().querySelectorAll('input:not([type="file"])')[0] as HTMLInputElement, 'Không xuất được bảng lương');
    await setValue(dlg().querySelector('textarea') as HTMLTextAreaElement, 'Bấm xuất Excel bị trống');
    await chooseFiles(dlg().querySelector('[data-testid="ticket-evidence-input"]') as HTMLInputElement, [new File(['p'], 'chup-man-hinh.png', { type: 'image/png' })]);
    expect(dlg().textContent).toContain('chup-man-hinh.png');
    await click(button('Gửi'));
    await waitFor(() => post.mock.calls.length === 2);
    expect(post.mock.calls[0][0]).toBe('portal/tickets');
    const fd = post.mock.calls[1][1] as FormData;
    expect([fd.get('entityType'), fd.get('entityId')]).toEqual(['TICKET', '44']);
  });
});
