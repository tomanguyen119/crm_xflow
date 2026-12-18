// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { Ticket } from '@/types/delivery';
import { isAgreedOverdue, pendingProposal, proposalErrors, type DueDateProposal } from './supportSla';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: vi.fn() },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Hỗ trợ A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { AgreedDeadlineCard, ContractSupportPackageCard, ConvertToOpportunityButton, PortalAgreedDeadlineCard } = await import('./SupportSlaComponents');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const ticket = (o: Partial<Ticket & { agreedDueDate?: string | null }> = {}): Ticket => ({
  id: 5, code: 'TK0000005', customerId: 1, customerName: 'ACME', ticketType: 'SUPPORT', title: 'Lỗi in phiếu lương', impact: 'HIGH', priority: 'HIGH', status: 'IN_PROGRESS',
  channel: 'PORTAL', responseBreached: false, resolutionBreached: false, reopenCount: 0, createdAt: '2026-12-10T02:00:00Z', description: '...', ...o,
});
const proposal = (o: Partial<DueDateProposal> = {}): DueDateProposal => ({
  id: 11, ticketId: 5, proposedDate: '2026-12-24T00:00:00', reason: 'Cần phối hợp đội phát triển', status: 'PENDING', proposedByName: 'Hỗ trợ A',
  proposedAt: '2026-12-18T02:00:00Z', ...o,
});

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
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const dialog = () => body().querySelector('[role="dialog"]') as HTMLElement | null;

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set();
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('supportSla helpers', () => {
  it('flags an agreed date as overdue only before today and while the ticket is open', () => {
    expect(isAgreedOverdue('2026-12-17T00:00:00', 'IN_PROGRESS', '2026-12-18')).toBe(true);
    expect(isAgreedOverdue('2026-12-18', 'IN_PROGRESS', '2026-12-18')).toBe(false);
    expect(isAgreedOverdue('2026-12-01', 'RESOLVED', '2026-12-18')).toBe(false);
    expect(isAgreedOverdue(null, 'IN_PROGRESS', '2026-12-18')).toBe(false);
  });
  it('validates a proposal and finds the pending one', () => {
    expect(proposalErrors({ proposedDate: '2026-12-17', reason: 'x' }, '2026-12-18')).toEqual({ proposedDate: 'supportSla.datePast' });
    expect(proposalErrors({ proposedDate: '', reason: ' ' }, '2026-12-18')).toEqual({ proposedDate: 'validation.required', reason: 'validation.required' });
    expect(proposalErrors({ proposedDate: '2026-12-20', reason: 'ok' }, '2026-12-18')).toEqual({});
    expect(pendingProposal([proposal({ id: 1, status: 'DECLINED' }), proposal({ id: 2 })])?.id).toBe(2);
  });
});

describe('PortalAgreedDeadlineCard', () => {
  it('lets the customer decline the pending proposal only with a reason', async () => {
    get.mockResolvedValue([proposal(), proposal({ id: 10, status: 'DECLINED', proposedDate: '2026-12-30T00:00:00', responseNote: 'Quá muộn', respondedAt: '2026-12-17T02:00:00Z', responseChannel: 'PORTAL', respondedByName: 'Khách B' })]);
    post.mockResolvedValue(undefined);
    await render(<PortalAgreedDeadlineCard ticket={ticket()} />);
    await waitFor(() => !!body().querySelector('[data-testid="pending-proposal"]'));
    expect(get).toHaveBeenCalledWith('portal/tickets/5/due-date-proposals', undefined, expect.anything());
    expect(body().textContent).toContain('24/12/2026');
    expect(body().textContent).toContain('Quá muộn');
    await click(button('Không đồng ý'));
    await waitFor(() => !!dialog());
    const confirm = [...dialog()!.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Xác nhận') as HTMLButtonElement;
    expect(confirm.disabled).toBe(true);
    await setValue(dialog()!.querySelector('textarea') as HTMLTextAreaElement, 'Cần trước 20/12');
    await click(confirm);
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0]).toEqual(['portal/tickets/5/due-date-proposals/11/respond', { accepted: false, note: 'Cần trước 20/12' }]);
  });

  it('shows nothing when there is no agreed date and no proposal', async () => {
    get.mockResolvedValue([]);
    await render(<PortalAgreedDeadlineCard ticket={ticket()} />);
    await tick();
    expect(body().textContent).not.toContain('Hạn xử lý thống nhất');
  });
});

describe('AgreedDeadlineCard (staff)', () => {
  it('shows the agreed date as overdue, the recorded answer, and proposes only with tickets.manage', async () => {
    perms = new Set(['tickets.view', 'tickets.manage']);
    get.mockResolvedValue([proposal({ status: 'ACCEPTED', responseChannel: 'STAFF', customerContact: 'Chị Lan', respondedByName: 'Hỗ trợ A', respondedAt: '2026-12-18T03:00:00Z' })]);
    post.mockResolvedValue({ id: 12 });
    await render(<AgreedDeadlineCard ticket={ticket({ agreedDueDate: '2020-01-02T00:00:00' })} />);
    await waitFor(() => !!body().querySelector('[data-testid="due-date-proposals"]'));
    expect(body().textContent).toContain('02/01/2020');
    expect(body().textContent).toContain('Quá hạn');
    expect(body().textContent).toContain('Chị Lan');
    await click(button('Đề xuất hạn xử lý'));
    await waitFor(() => !!dialog());
    await click(button('Gửi đề xuất'));
    expect(post).not.toHaveBeenCalled();
    expect(dialog()!.textContent).toContain('Trường này là bắt buộc');
    await setValue(dialog()!.querySelector('input[type="date"]') as HTMLInputElement, '2099-01-05');
    await setValue(dialog()!.querySelector('textarea') as HTMLTextAreaElement, ' Chờ bản vá ');
    await click(button('Gửi đề xuất'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0]).toEqual(['tickets/5/due-date-proposals', { proposedDate: '2099-01-05', reason: 'Chờ bản vá' }]);
  });

  it('hides the proposal action without tickets.manage', async () => {
    perms = new Set(['tickets.view']);
    get.mockResolvedValue([proposal()]);
    await render(<AgreedDeadlineCard ticket={ticket()} />);
    await waitFor(() => !!body().querySelector('[data-testid="due-date-proposals"]'));
    expect(button('Đề xuất hạn xử lý')).toBeUndefined();
    expect(button('Ghi nhận ý kiến khách')).toBeUndefined();
  });
});

describe('Contract package and upgrade conversion', () => {
  it('shows the contract package and lets contracts.update holders change it', async () => {
    perms = new Set(['contracts.view', 'contracts.update']);
    get.mockResolvedValue({ contractId: 3, code: 'HD000003', status: 'SIGNED', supportPackage: 'PREMIUM', coverageActive: true, policyCount: 2 });
    put.mockResolvedValue({});
    await render(<ContractSupportPackageCard contractId={3} />);
    await waitFor(() => !!body().querySelector('[data-testid="contract-support-package"]'));
    expect(body().textContent).toContain('Cao cấp');
    expect(body().textContent).toContain('2 chính sách SLA');
    await click(button('Sửa'));
    await waitFor(() => !!dialog());
    const select = dialog()!.querySelector('select') as HTMLSelectElement;
    await act(async () => { select.value = 'BASIC'; select.dispatchEvent(new Event('change', { bubbles: true })); });
    await click(button('Lưu'));
    await waitFor(() => put.mock.calls.length === 1);
    expect(put.mock.calls[0]).toEqual(['contracts/3/support-package', { supportPackage: 'BASIC', reason: null }]);
  });

  it('hides editing without contracts.update and disables conversion of an in-scope ticket', async () => {
    perms = new Set(['contracts.view', 'tickets.view', 'opportunities.create']);
    get.mockResolvedValue({ contractId: 3, code: 'HD000003', status: 'SIGNED', supportPackage: null, coverageActive: true, policyCount: 0 });
    await render(<><ContractSupportPackageCard contractId={3} /><ConvertToOpportunityButton ticket={ticket({ scopeDecision: 'IN_SCOPE' })} /></>);
    await waitFor(() => !!body().querySelector('[data-testid="contract-support-package"]'));
    expect(button('Sửa')).toBeUndefined();
    expect(body().textContent).toContain('Không có gói');
    expect(button('Tạo cơ hội nâng cấp')!.disabled).toBe(true);
  });
});
