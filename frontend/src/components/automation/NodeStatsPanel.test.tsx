// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { NodeRecipient, NodeStatsResult } from '@/lib/campaignNodes';

const get = vi.fn();
const post = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: vi.fn(), del: vi.fn() },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 1, fullName: 'Quản trị' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { NodeStatsPanel } = await import('./NodeStatsPanel');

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
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 1500)}`); await tick(); }
};
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const dialog = () => body().querySelector('[role="dialog"]') as HTMLElement | null;

const stats: NodeStatsResult = {
  workflowId: 9, includeTestRuns: false, nodes: [
    { nodeId: 'w1', nodeType: 'wait_for_reply', visits: 5, executions: 3, logStatuses: [{ code: 'OK', count: 2 }, { code: 'WAITING', count: 3 }],
      outcomes: [{ code: 'REPLIED', count: 1 }, { code: 'TIMED_OUT', count: 1 }, { code: 'WAITING', count: 3 }], waitingNow: 1 },
    { nodeId: 'end', nodeType: 'end', visits: 1, executions: 1, logStatuses: [{ code: 'OK', count: 1 }], outcomes: [], waitingNow: 0 },
  ],
};
const recipient = (o: Partial<NodeRecipient> = {}): NodeRecipient => ({
  id: 1, executionId: 41, executionStatus: 'WAITING', recipientType: 'LEAD', recipientId: 7, recipientName: 'Nguyễn Văn An', outcome: 'WAITING',
  detail: 'Đang chờ', isTestRun: false, createdAt: '2026-12-18T01:00:00', waitId: 15, waitStatus: 'WAITING', waitDeadlineAt: '2026-12-21T01:00:00', ...o,
});

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['automation.view', 'automation.manage']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset();
  get.mockImplementation((path: string) => Promise.resolve(path.endsWith('/recipients')
    ? { items: [recipient(), recipient({ id: 2, executionId: 42, executionStatus: 'COMPLETED', outcome: 'REPLIED', waitStatus: 'REPLIED', recipientName: 'Trần Thị Bình' })], total: 2, page: 1, pageSize: 20 }
    : stats));
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('NodeStatsPanel', () => {
  it('shows per-node outcomes and lets a manager mark a waiting recipient as replied', async () => {
    post.mockResolvedValue({ replyId: 3 });
    await render(<NodeStatsPanel workflowId={9} />);
    await waitFor(() => body().textContent!.includes('Chờ phản hồi'));
    expect(get).toHaveBeenCalledWith('workflows/9/node-stats', { from: undefined, to: undefined, includeTestRuns: false }, expect.anything());
    expect(body().textContent).toContain('Đã phản hồi: 1');
    expect(body().textContent).toContain('Hết hạn chờ: 1');

    await click([...body().querySelectorAll('button')].find((b) => b.textContent?.includes('Đã phản hồi: 1')));
    await waitFor(() => body().textContent!.includes('Nguyễn Văn An'));
    expect(get).toHaveBeenCalledWith('workflows/9/node-stats/w1/recipients', expect.objectContaining({ outcome: 'REPLIED', page: 1 }), expect.anything());
    // only the waiting recipient has the action
    const marks = [...body().querySelectorAll('button')].filter((b) => b.textContent?.trim() === 'Đánh dấu đã phản hồi');
    expect(marks).toHaveLength(1);
    await click(marks[0]);
    await waitFor(() => !!dialog());
    const note = dialog()!.querySelector('textarea, input') as HTMLTextAreaElement;
    await act(async () => {
      const proto = note instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
      Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(note, 'Khách gọi điện');
      note.dispatchEvent(new Event('input', { bubbles: true }));
    });
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Đánh dấu đã phản hồi'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('reply-waits/15/mark-replied', { note: 'Khách gọi điện' });
  });

  it('hides the action without automation.manage', async () => {
    perms = new Set(['automation.view']);
    await render(<NodeStatsPanel workflowId={9} />);
    await waitFor(() => body().textContent!.includes('Chờ phản hồi'));
    await click(body().querySelector('tbody tr'));
    await waitFor(() => body().textContent!.includes('Nguyễn Văn An'));
    expect(button('Đánh dấu đã phản hồi')).toBeUndefined();
  });
});
