// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { DataSubmission, DataSubmissionHistory } from '@/types/delivery';

const get = vi.fn();
const post = vi.fn();
const download = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), download: (...a: unknown[]) => download(...a) },
}));
const { DataSubmissionsPanel } = await import('./DataSubmissionsPanel');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const sub = (o: Partial<DataSubmission> = {}): DataSubmission => ({
  id: 12, fileId: 102, fileName: 'luong-v2.csv', sizeBytes: 120, category: 'EMPLOYEES', title: 'Bảng lương', note: null, status: 'NEEDS_INFO',
  reviewNote: 'Thiếu cột phòng ban', submittedByName: 'Khách A', submittedAt: '2026-12-10T02:00:00Z', versionNo: 2, versionCount: 2, rootSubmissionId: 11,
  previousSubmissionId: 11, canResubmit: true, ...o,
});
const history = (internal: string | null): DataSubmissionHistory => ({
  rootSubmissionId: 11,
  versions: [
    { id: 12, versionNo: 2, fileId: 102, fileName: 'luong-v2.csv', category: 'EMPLOYEES', title: 'Bảng lương', status: 'NEEDS_INFO', submittedAt: '2026-12-10T02:00:00Z', previousSubmissionId: 11 },
    { id: 11, versionNo: 1, fileId: 101, fileName: 'luong-v1.csv', category: 'EMPLOYEES', title: 'Bảng lương', status: 'NEEDS_INFO', submittedAt: '2026-12-09T02:00:00Z', supersededById: 12 },
  ],
  history: [
    { id: 1, submissionId: 11, versionNo: 1, action: 'SUBMITTED', toStatus: 'SUBMITTED', fileId: 101, fileName: 'luong-v1.csv', actorName: 'Khách A', actorType: 'CUSTOMER', createdAt: '2026-12-09T02:00:00Z' },
    { id: 2, submissionId: 11, versionNo: 1, action: 'REVIEWED', fromStatus: 'SUBMITTED', toStatus: 'NEEDS_INFO', note: 'Thiếu mã NV', internalNote: internal, actorName: 'PM B', actorType: 'STAFF', createdAt: '2026-12-09T05:00:00Z' },
    { id: 3, submissionId: 12, versionNo: 2, action: 'RESUBMITTED', fromStatus: 'NEEDS_INFO', toStatus: 'SUBMITTED', fileId: 102, fileName: 'luong-v2.csv', actorName: 'Khách A', actorType: 'CUSTOMER', createdAt: '2026-12-10T02:00:00Z' },
  ],
});

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => { root.render(<QueryClientProvider client={qc}><ToastProvider>{el}</ToastProvider></QueryClientProvider>); });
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
const setSelect = async (el: HTMLSelectElement, value: string) => {
  await act(async () => { Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('change', { bubbles: true })); });
};
const dialog = () => body().querySelector('[role="dialog"]') as HTMLElement | null;

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); download.mockReset(); download.mockResolvedValue(undefined);
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('Customer data center', () => {
  it('portal: shows the version and sends a corrected file as a new version', async () => {
    get.mockImplementation((url: string) => Promise.resolve(url.endsWith('/history') ? history(null) : [sub(), sub({ id: 20, title: 'Phòng ban', status: 'VALID', canResubmit: false, versionNo: 1, versionCount: 1 })]));
    post.mockImplementation((url: string) => Promise.resolve(url === 'files' ? { id: 103 } : { id: 13 }));
    await render(<DataSubmissionsPanel projectId={5} basePath="portal/projects/5" canUpload canResubmit />);
    await waitFor(() => body().textContent!.includes('Bảng lương'));
    expect(body().textContent).toContain('v2');
    expect(body().textContent).toContain('2 phiên bản');
    // only the submission that needs correction offers "Gửi bản sửa"
    expect([...body().querySelectorAll('button')].filter((b) => b.textContent?.trim() === 'Gửi bản sửa')).toHaveLength(1);
    expect(button('Kiểm tra')).toBeUndefined();

    await click(button('Gửi bản sửa'));
    expect(dialog()!.textContent).toContain('phiên bản 3');
    expect(dialog()!.textContent).toContain('Thiếu cột phòng ban');
    // a file is required
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Gửi bản sửa'));
    expect(post).not.toHaveBeenCalled();
    const input = dialog()!.querySelector('[data-testid="resubmit-file"]') as HTMLInputElement;
    const f = new File(['a,b'], 'luong-v3.csv', { type: 'text/csv' });
    Object.defineProperty(input, 'files', { value: [f] });
    await act(async () => { input.dispatchEvent(new Event('change', { bubbles: true })); });
    await setValue(dialog()!.querySelector('textarea')!, 'Đã thêm phòng ban');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Gửi bản sửa'));
    await waitFor(() => post.mock.calls.length === 2);
    expect(post.mock.calls[0][0]).toBe('files');
    expect(post.mock.calls[1]).toEqual(['portal/projects/5/data-submissions/12/resubmit', { fileId: 103, title: null, note: 'Đã thêm phòng ban' }]);
  });

  it('shows the version chain and timeline; internal notes only for staff', async () => {
    get.mockImplementation((url: string) => Promise.resolve(url.endsWith('/history') ? history('Khách hay gửi thiếu') : [sub({ canResubmit: false })]));
    await render(<DataSubmissionsPanel projectId={5} basePath="projects/5" canReview />);
    await waitFor(() => !!button('Lịch sử'));
    expect(button('Gửi bản sửa')).toBeUndefined();
    await click(button('Lịch sử'));
    await waitFor(() => !!body().querySelector('[data-testid="data-history"]'));
    expect(get).toHaveBeenCalledWith('projects/5/data-submissions/12/history');
    expect(body().querySelector('[data-testid="data-version-1"]')!.textContent).toContain('Đã thay thế');
    expect(body().querySelector('[data-testid="data-version-2"]')!.textContent).toContain('Mới nhất');
    const actions = [...body().querySelectorAll('[data-testid="data-action"]')].map((a) => a.textContent);
    expect(actions).toHaveLength(3);
    expect(actions[1]).toContain('Thiếu mã NV');
    expect(body().querySelector('[data-testid="data-internal-note"]')!.textContent).toContain('Khách hay gửi thiếu');
    // old versions remain downloadable
    await click([...body().querySelectorAll('[data-testid="data-version-1"] button')][0]);
    expect(download).toHaveBeenCalledWith('files/101/download', 'luong-v1.csv');
  });

  it('staff review requires a reason for NEEDS_INFO and sends the internal note', async () => {
    get.mockResolvedValue([sub({ status: 'SUBMITTED', canResubmit: false, versionNo: 1, versionCount: 1 })]);
    post.mockResolvedValue(undefined);
    await render(<DataSubmissionsPanel projectId={5} basePath="projects/5" canReview />);
    await waitFor(() => !!button('Kiểm tra'));
    await click(button('Kiểm tra'));
    await setSelect(dialog()!.querySelector('select')!, 'NEEDS_INFO');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Lưu'));
    expect(post).not.toHaveBeenCalled();
    expect(dialog()!.textContent).toContain('Vui lòng nêu lý do');
    const [reason, internal] = [...dialog()!.querySelectorAll('textarea')];
    await setValue(reason, 'Thiếu cột phòng ban');
    await setValue(internal, 'Nhắc khách lần 2');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Lưu'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post).toHaveBeenCalledWith('projects/5/data-submissions/12/review', { status: 'NEEDS_INFO', reviewNote: 'Thiếu cột phòng ban', internalNote: 'Nhắc khách lần 2' });
  });
});
