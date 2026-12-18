// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { RenewalCase, ServiceTerm } from '@/lib/renewals';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: vi.fn() },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Sales A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { default: RenewalsPage } = await import('./RenewalsPage');
const { ServiceTermsPanel } = await import('@/components/renewals/ServiceTermsPanel');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const kase = (o: Partial<RenewalCase> = {}): RenewalCase => ({
  id: 5, code: 'GH000005', serviceTermId: 11, termName: 'Hosting năm', termStatus: 'ACTIVE', termEndDate: '2027-01-15', renewalPrice: 12_000_000, billingCycle: 'ANNUAL',
  currency: 'VND', contractId: 3, contractCode: 'HD-3', contractTitle: 'HĐ phần mềm', customerId: 2, customerName: 'ACME', caseType: 'HOSTING', daysRemaining: 28,
  status: 'OPEN', ownerUserId: 7, ownerName: 'Sales A', quotationId: null, createdAt: '2026-12-01T00:00:00Z',
  logs: [{ id: 1, logType: 'CREATED', occurredAt: '2026-12-01T00:00:00Z', note: 'Mở tự động' }], ...o,
});
const term = (o: Partial<ServiceTerm> = {}): ServiceTerm => ({
  id: 11, contractId: 3, contractCode: 'HD-3', customerId: 2, customerName: 'ACME', termType: 'HOSTING', name: 'Hosting năm', startDate: '2026-01-16', endDate: '2027-01-15',
  renewalPrice: 12_000_000, vatPercent: 10, currency: 'VND', billingCycle: 'ANNUAL', status: 'ACTIVE', source: 'MANUAL', daysRemaining: 28, caseId: null, ...o,
});
const paged = <T,>(items: T[]) => ({ items, total: items.length, page: 1, pageSize: 20 });

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element, url = '/renewals', path = '/renewals') => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path={path} element={el} /><Route path="/quotations/:id" element={<div data-testid="quotation-page" />} /></Routes>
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
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : el instanceof HTMLSelectElement ? HTMLSelectElement.prototype : HTMLInputElement.prototype;
  await act(async () => {
    Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value);
    el.dispatchEvent(new Event(el instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }));
  });
};
const byLabel = <T extends Element>(label: string) => [...body().querySelectorAll(`[aria-label="${label}"]`)].pop() as T;

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['renewals.view', 'renewals.manage', 'quotations.create', 'contracts.view']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('RenewalsPage', () => {
  it('lists cases with filters sent to the API and opens the case drawer', async () => {
    get.mockImplementation(async (p: string) => (p === 'renewals/5' ? kase() : paged([kase()])));
    await render(<RenewalsPage />);
    await waitFor(() => body().textContent!.includes('GH000005'));
    expect(get).toHaveBeenCalledWith('renewals', expect.objectContaining({ activeOnly: true, page: 1 }), expect.anything());

    await setValue(byLabel<HTMLSelectElement>('Ngày hết hạn'), '30');
    await waitFor(() => get.mock.calls.some(([p, q]) => p === 'renewals' && (q as { windowDays?: string }).windowDays === '30'));

    await click([...body().querySelectorAll('tbody tr')][0]);
    await waitFor(() => !!body().querySelector('[data-testid="renewal-case"]'));
    expect(body().textContent).toContain('Hồ sơ gia hạn GH000005');
    expect(body().textContent).toContain('Mở tự động');
  });

  it('requires a lost reason and posts the status change', async () => {
    get.mockImplementation(async (p: string) => (p === 'renewals/5' ? kase({ status: 'CONTACTED' }) : paged([])));
    post.mockResolvedValue(kase({ status: 'LOST', lostReason: 'Chuyển nhà cung cấp' }));
    await render(<RenewalsPage />, '/renewals?case=5');
    await waitFor(() => !!button('Đổi trạng thái'));
    await click(button('Đổi trạng thái'));
    await setValue(byLabel<HTMLSelectElement>('Trạng thái mới'), 'LOST');
    await click(button('Lưu'));
    expect(post).not.toHaveBeenCalled();
    expect(body().textContent).toContain('Trường này là bắt buộc');

    await setValue(byLabel<HTMLTextAreaElement>('Lý do'), 'Chuyển nhà cung cấp');
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post).toHaveBeenCalledWith('renewals/5/status', { status: 'LOST', reason: 'Chuyển nhà cung cấp' });
  });

  it('creates a renewal quotation and navigates to it', async () => {
    get.mockImplementation(async (p: string) => (p === 'renewals/5' ? kase() : paged([])));
    post.mockResolvedValue(kase({ status: 'QUOTED', quotationId: 42 }));
    await render(<RenewalsPage />, '/renewals?case=5');
    await waitFor(() => !!button('Tạo báo giá gia hạn'));
    await click(button('Tạo báo giá gia hạn'));
    await setValue(byLabel<HTMLInputElement>('Số kỳ gia hạn'), '2');
    await click(button('Tạo mới') ?? button('Tạo'));
    await waitFor(() => !!body().querySelector('[data-testid="quotation-page"]'));
    expect(post).toHaveBeenCalledWith('renewals/5/quotation', { periods: 2, validUntil: null, note: null });
  });

  it('hides case actions without renewals.manage', async () => {
    perms = new Set(['renewals.view']);
    get.mockImplementation(async (p: string) => (p === 'renewals/5' ? kase() : paged([])));
    await render(<RenewalsPage />, '/renewals?case=5');
    await waitFor(() => !!body().querySelector('[data-testid="renewal-case"]'));
    expect(button('Ghi nhận liên hệ')).toBeUndefined();
    expect(button('Tạo báo giá gia hạn')).toBeUndefined();
  });

  it('opens a case from the expiring list', async () => {
    get.mockImplementation(async (p: string) => (p === 'renewals/expiring' ? paged([term()]) : p === 'renewals/5' ? kase() : paged([])));
    post.mockResolvedValue(kase());
    await render(<RenewalsPage />, '/renewals?tab=expiring');
    await waitFor(() => !!button('Mở hồ sơ gia hạn'));
    expect(get).toHaveBeenCalledWith('renewals/expiring', expect.objectContaining({ windowDays: '90', includeExpired: true }), expect.anything());
    await click(button('Mở hồ sơ gia hạn'));
    await waitFor(() => !!body().querySelector('[data-testid="renewal-case"]'));
    expect(post).toHaveBeenCalledWith('service-terms/11/renewal-case');
  });

  it('validates and saves the reminder cycle (admin only)', async () => {
    perms = new Set(['renewals.view', 'settings.manage']);
    get.mockResolvedValue({ daysBefore: [90, 60, 30, 7, 0], daysAfter: [7], windowDays: 90, lookbackDays: 30 });
    put.mockResolvedValue({ daysBefore: [45, 0], daysAfter: [3], windowDays: 45, lookbackDays: 30 });
    await render(<RenewalsPage />, '/renewals?tab=settings');
    await waitFor(() => byLabel<HTMLInputElement>('Nhắc trước ngày hết hạn (ngày)')?.value === '90, 60, 30, 7, 0');
    await setValue(byLabel<HTMLInputElement>('Nhắc trước ngày hết hạn (ngày)'), '45, 45');
    await click(button('Lưu'));
    expect(put).not.toHaveBeenCalled();
    expect(body().textContent).toContain('Các mốc không được trùng nhau.');

    await setValue(byLabel<HTMLInputElement>('Nhắc trước ngày hết hạn (ngày)'), '0 45');
    await setValue(byLabel<HTMLInputElement>('Nhắc sau ngày hết hạn (ngày)'), '3');
    await click(button('Lưu'));
    await waitFor(() => put.mock.calls.length === 1);
    expect(put).toHaveBeenCalledWith('renewals/settings', { daysBefore: [45, 0], daysAfter: [3] });
  });

  it('shows the reminder cycle read-only without settings.manage', async () => {
    get.mockResolvedValue({ daysBefore: [90, 60, 30, 7, 0], daysAfter: [7], windowDays: 90, lookbackDays: 30 });
    await render(<RenewalsPage />, '/renewals?tab=settings');
    await waitFor(() => body().textContent!.includes('Chỉ quản trị viên được thay đổi chu kỳ nhắc hạn.'));
    expect(byLabel<HTMLInputElement>('Nhắc trước ngày hết hạn (ngày)').disabled).toBe(true);
  });
});

describe('ServiceTermsPanel', () => {
  it('lists the contract terms and validates the add form', async () => {
    perms = new Set(['renewals.view', 'renewals.manage', 'renewals.terms.manage', 'contracts.view']);
    get.mockImplementation(async (p: string) => (p === 'service-terms' ? [term()] : paged([])));
    await render(<ServiceTermsPanel contractId={3} contractActive />, '/c', '/c');
    await waitFor(() => body().textContent!.includes('Hosting năm'));
    expect(get).toHaveBeenCalledWith('service-terms', { contractId: 3 }, expect.anything());
    await click(button('Thêm dịch vụ'));
    await click(button('Lưu'));
    expect(post).not.toHaveBeenCalled();
    expect(body().textContent).toContain('Trường này là bắt buộc');
  });

  it('disables adding terms on an inactive contract and hides editing without permission', async () => {
    perms = new Set(['renewals.view', 'renewals.terms.manage']);
    get.mockResolvedValue([]);
    await render(<ServiceTermsPanel contractId={3} contractActive={false} />, '/c', '/c');
    await waitFor(() => body().textContent!.includes('Hợp đồng chưa có dịch vụ định kỳ nào.'));
    expect(button('Thêm dịch vụ')!.disabled).toBe(true);
    act(() => root.unmount());
    root = createRoot(host);
    perms = new Set(['renewals.view']);
    await render(<ServiceTermsPanel contractId={3} contractActive />, '/c', '/c');
    await waitFor(() => body().textContent!.includes('Hợp đồng chưa có dịch vụ định kỳ nào.'));
    expect(button('Thêm dịch vụ')).toBeUndefined();
  });
});
