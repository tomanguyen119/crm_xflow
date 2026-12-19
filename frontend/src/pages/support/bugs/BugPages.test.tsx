// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { Ticket } from '@/types/delivery';
import type { Bug, BugTicketLink } from './bugs';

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
  useAuth: () => ({ user: { id: 7, fullName: 'Dev A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { BugDetailPage, BugsPage } = await import('./BugPages');
const { TicketBugsCard } = await import('./TicketBugsCard');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const link = (o: Partial<BugTicketLink> = {}): BugTicketLink => ({
  bugId: 4, bugCode: 'BUG000004', bugTitle: 'Lỗi tính lương', bugStatus: 'IN_PROGRESS', bugSeverity: 'HIGH', fixVersion: null, ticketId: 12, ticketCode: 'TK000012',
  ticketTitle: 'Không tính được lương', ticketStatus: 'IN_PROGRESS', ticketPriority: 'HIGH', customerId: 2, customerName: 'ACME', linkedAt: '2026-12-10T02:00:00Z', ...o,
});
const bug = (o: Partial<Bug> = {}): Bug => ({
  id: 4, code: 'BUG000004', title: 'Lỗi tính lương', description: 'Sai công thức', severity: 'HIGH', status: 'IN_PROGRESS', productName: 'HRM', createdAt: '2026-12-10T01:00:00Z',
  rowVersion: 'AAA=', nextStatuses: ['FIXED', 'CONFIRMED'], tickets: [link()], history: [{ id: 1, field: 'Status', oldValue: null, newValue: 'NEW', changedAt: '2026-12-10T01:00:00Z' }], ...o,
});
const ticket = (o: Partial<Ticket> = {}): Ticket => ({
  id: 12, code: 'TK000012', customerId: 2, customerName: 'ACME', ticketType: 'BUG', title: 'Không tính được lương', impact: 'HIGH', priority: 'HIGH', status: 'IN_PROGRESS',
  productId: 3, ...o,
} as Ticket);

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element, url: string, path: string) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path={path} element={el} /><Route path="/bugs/:id" element={<div data-testid="bug-page" />} /></Routes>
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
const button = (text: string) => [...body().querySelectorAll('button')].filter((b) => b.textContent?.trim() === text).pop() as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => {
    Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value);
    el.dispatchEvent(new Event('input', { bubbles: true }));
  });
};
const t = (k: string) => i18n.t(k as never) as string;

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['bugs.view', 'bugs.manage', 'tickets.view', 'tickets.manage']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset(); del.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('BugsPage', () => {
  it('lists open bugs with their ticket counts', async () => {
    get.mockResolvedValue({ items: [{ ...bug(), ticketCount: 3, openTicketCount: 2 }], total: 1, page: 1, pageSize: 20 });
    await render(<BugsPage />, '/bugs', '/bugs');
    await waitFor(() => body().textContent!.includes('BUG000004'));
    expect(get).toHaveBeenCalledWith('bugs', expect.objectContaining({ openOnly: 'true' }), expect.anything());
    expect(body().textContent).toContain('2 mở / 3');
    expect(body().textContent).toContain(t('supportX.bugStatus.IN_PROGRESS'));
    expect(button(t('supportX.createBug'))).toBeTruthy();
  });

  it('hides creation without bugs.manage', async () => {
    perms = new Set(['bugs.view']);
    get.mockResolvedValue({ items: [], total: 0, page: 1, pageSize: 20 });
    await render(<BugsPage />, '/bugs', '/bugs');
    await waitFor(() => body().textContent!.includes(t('supportX.noBugs')));
    expect(button(t('supportX.createBug'))).toBeUndefined();
  });
});

describe('BugDetailPage', () => {
  it('requires the fix version before marking the bug FIXED, then posts the transition', async () => {
    get.mockResolvedValue(bug());
    post.mockResolvedValue(bug({ status: 'FIXED' }));
    await render(<BugDetailPage />, '/bugs/4', '/bugs/:id');
    await waitFor(() => !!body().querySelector('[data-testid="bug-transitions"]'));
    expect(body().textContent).toContain('TK000012');
    await click(button(t('supportX.bugStatus.FIXED')));
    await click(button(t('common.confirm')));
    expect(body().textContent).toContain(t('supportX.fixVersionRequired'));
    expect(post).not.toHaveBeenCalled();
    expect(body().textContent).toContain(t('supportX.informHint'));
    const input = [...body().querySelectorAll('input')].pop() as HTMLInputElement;
    await setValue(input, '2.4.1');
    await click(button(t('common.confirm')));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('bugs/4/status', { status: 'FIXED', note: null, fixVersion: '2.4.1', duplicateOfBugId: null });
  });

  it('unlinks a ticket after confirmation', async () => {
    get.mockResolvedValue(bug());
    del.mockResolvedValue(undefined);
    await render(<BugDetailPage />, '/bugs/4', '/bugs/:id');
    await waitFor(() => !!button(t('supportX.unlink')));
    await click(button(t('supportX.unlink')));
    await waitFor(() => body().textContent!.includes('TK000012 khỏi bug'));
    const confirm = [...body().querySelectorAll('button')].filter((b) => b.textContent?.trim() === t('common.confirm') || b.textContent?.trim() === t('supportX.unlink')).pop();
    await click(confirm);
    await waitFor(() => del.mock.calls.length > 0);
    expect(del).toHaveBeenCalledWith('bugs/4/tickets/12');
  });

  it('is read-only without bugs.manage', async () => {
    perms = new Set(['bugs.view']);
    get.mockResolvedValue(bug());
    await render(<BugDetailPage />, '/bugs/4', '/bugs/:id');
    await waitFor(() => body().textContent!.includes('Sai công thức'));
    expect(body().querySelector('[data-testid="bug-transitions"]')).toBeNull();
    expect(button(t('supportX.unlink'))).toBeUndefined();
    expect(body().querySelector('a[href="/tickets/12"]')).toBeNull();
  });
});

describe('TicketBugsCard', () => {
  it('shows the linked bug status and no actions while an open bug is linked', async () => {
    get.mockResolvedValue([link({ bugStatus: 'FIXED', fixVersion: '2.4.1' })]);
    await render(<TicketBugsCard ticket={ticket()} />, '/tickets/12', '/tickets/:id');
    await waitFor(() => !!body().querySelector('[data-testid="ticket-bugs"]'));
    expect(body().textContent).toContain(t('supportX.bugStatus.FIXED'));
    expect(body().textContent).toContain('2.4.1');
    expect(body().querySelector('a[href="/bugs/4"]')).not.toBeNull();
    expect(button(t('supportX.convertToBug'))).toBeUndefined();
  });

  it('converts a defect ticket into a bug and opens it', async () => {
    get.mockResolvedValue([]);
    post.mockResolvedValue({ id: 9 });
    await render(<TicketBugsCard ticket={ticket()} />, '/tickets/12', '/tickets/:id');
    await waitFor(() => !!button(t('supportX.convertToBug')));
    await click(button(t('supportX.convertToBug')));
    await click(button(t('common.save')));
    await waitFor(() => !!body().querySelector('[data-testid="bug-page"]'));
    expect(post).toHaveBeenCalledWith('tickets/12/bug', expect.objectContaining({ title: 'Không tính được lương', severity: 'HIGH' }));
  });

  it('offers nothing for a change request ticket', async () => {
    get.mockResolvedValue([]);
    await render(<TicketBugsCard ticket={ticket({ ticketType: 'CHANGE_REQUEST' })} />, '/tickets/12', '/tickets/:id');
    await tick(); await tick();
    expect(body().textContent).not.toContain(t('supportX.ticketBugs'));
  });
});
