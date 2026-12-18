// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ApiError } from '@/lib/api';
import { ToastProvider } from '@/lib/toast';
import type { Payment, Refund } from '@/types/models';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
const del = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: (...a: unknown[]) => del(...a) },
}));
let perms = new Set<string>(['payments.view', 'payments.record', 'payments.confirm', 'contracts.view']);
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Kế toán A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { RefundDialog } = await import('./RefundDialog');
const { default: RefundsPage } = await import('./RefundsPage');
const { default: PaymentDetailPage } = await import('./PaymentDetailPage');
const { default: HolidaysPage } = await import('@/pages/system/HolidaysPage');
const { default: ContractDetailPage } = await import('@/pages/contracts/ContractDetailPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const refund = (o: Partial<Refund> = {}): Refund => ({
  id: 31, paymentId: 9, paymentCode: 'PAY-9', contractId: 3, contractCode: 'HD-3', customerName: 'ACME', amount: 2_000_000, reason: 'Khách hủy hạng mục',
  method: 'BANK_TRANSFER', refundedAt: '2026-12-15', reference: null, status: 'PENDING_APPROVAL', requestedBy: 8, requestedByName: 'Người khác',
  requestedAt: '2026-12-15T02:00:00Z', decidedBy: null, decidedByName: null, decidedAt: null, decisionNote: null, rowVersion: 'AA', ...o,
});
const payment = (o: Partial<Payment> = {}): Payment => ({
  id: 9, code: 'PAY-9', contractId: 3, contractCode: 'HD-3', amount: 10_000_000, currency: 'VND', paidAt: '2026-12-01', method: 'BANK_TRANSFER', status: 'CONFIRMED',
  refundedAmount: 1_000_000, refunds: [refund(), refund({ id: 30, status: 'CONFIRMED', amount: 1_000_000 })], ...o,
});

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element, url = '/', path = '/') => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path={path} element={el} /></Routes>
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
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | HTMLTextAreaElement, value: string) => {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const dialog = () => body().querySelector('[role="dialog"]') as HTMLElement | null;

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['payments.view', 'payments.record', 'payments.confirm', 'contracts.view']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset(); del.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('RefundDialog', () => {
  it('shows the maximum net of confirmed and pending refunds and blocks a larger amount client-side', async () => {
    get.mockResolvedValue(payment());
    await render(<RefundDialog paymentId={9} onClose={() => undefined} />);
    await waitFor(() => !!body().querySelector('[data-testid="refund-summary"]'));
    expect(get).toHaveBeenCalledWith('payments/9', undefined, expect.anything());
    // 10.000.000 − 1.000.000 refunded − 2.000.000 pending
    expect(dialog()!.textContent).toContain('Tối đa 7.000.000');
    const amount = dialog()!.querySelector('input[name="amount"]') as HTMLInputElement;
    await setValue(amount, '8000000');
    expect(amount.value).toBe('8.000.000');
    await setValue(dialog()!.querySelector('textarea') as HTMLTextAreaElement, 'Khách hủy');
    await click(body().querySelector('[data-testid="refund-submit"]'));
    await waitFor(() => dialog()!.textContent!.includes('Số tiền hoàn tối đa là 7.000.000'));
    expect(post).not.toHaveBeenCalled();
  });

  it('posts the refund and shows 422 refund_exceeds_payment on the amount field', async () => {
    get.mockResolvedValue(payment());
    post.mockRejectedValueOnce(new ApiError(422, { title: 'Refund exceeds', status: 422, code: 'refund_exceeds_payment' } as never));
    await render(<RefundDialog paymentId={9} onClose={() => undefined} />);
    await waitFor(() => !!dialog()?.querySelector('input[name="amount"]'));
    await setValue(dialog()!.querySelector('input[name="amount"]') as HTMLInputElement, '500.000');
    await setValue(dialog()!.querySelector('textarea') as HTMLTextAreaElement, '  Khách hủy hạng mục  ');
    await click(body().querySelector('[data-testid="refund-submit"]'));
    await waitFor(() => post.mock.calls.length === 1);
    const [path, sent] = post.mock.calls[0];
    expect(path).toBe('payments/9/refunds');
    expect(sent).toMatchObject({ amount: 500_000, reason: 'Khách hủy hạng mục', method: 'BANK_TRANSFER', reference: null });
    expect(sent.refundedAt).toMatch(/^\d{4}-\d{2}-\d{2}$/);
    await waitFor(() => dialog()!.textContent!.includes('Số tiền hoàn vượt quá số còn có thể hoàn'));
  });

  it('puts 400 field errors on their inputs', async () => {
    get.mockResolvedValue(payment());
    post.mockRejectedValueOnce(new ApiError(400, { title: 'Validation', status: 400, code: 'validation_failed', errors: { RefundedAt: ['Ngày hoàn không được ở tương lai / Refund date cannot be in the future'] } } as never));
    await render(<RefundDialog paymentId={9} onClose={() => undefined} />);
    await waitFor(() => !!dialog()?.querySelector('input[name="amount"]'));
    await setValue(dialog()!.querySelector('input[name="amount"]') as HTMLInputElement, '1000');
    await setValue(dialog()!.querySelector('textarea') as HTMLTextAreaElement, 'r');
    await click(body().querySelector('[data-testid="refund-submit"]'));
    await waitFor(() => dialog()!.textContent!.includes('Ngày hoàn không được ở tương lai'));
  });
});

describe('RefundsPage', () => {
  it('lists the approval queue by default; the requester cannot approve; others approve and reject with a note', async () => {
    get.mockResolvedValue({ items: [refund({ id: 31 }), refund({ id: 32, requestedBy: 7, requestedByName: 'Kế toán A' })], total: 2, page: 1, pageSize: 20 });
    post.mockResolvedValue(undefined);
    await render(<RefundsPage />, '/payments/refunds', '/payments/refunds');
    await waitFor(() => body().textContent!.includes('Kế toán A'));
    expect(get.mock.calls[0][0]).toBe('payments/refunds');
    expect(get.mock.calls[0][1]).toMatchObject({ status: 'PENDING_APPROVAL', page: 1, pageSize: 20 });
    const own = body().querySelector('[data-testid="approve-own-disabled"]') as HTMLElement;
    expect(own.title).toContain('không thể tự duyệt');
    expect(own.querySelector('button')!.disabled).toBe(true);

    await click(button('Duyệt'));
    await waitFor(() => !!dialog());
    expect(dialog()!.textContent).toContain('PAY-9');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent === 'Duyệt'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post).toHaveBeenCalledWith('payments/refunds/31/approve', { note: null });

    await waitFor(() => !dialog());
    await click(button('Từ chối'));
    await waitFor(() => !!dialog());
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent === 'Từ chối'));
    expect(post).toHaveBeenCalledTimes(1); // note required
    await setValue(dialog()!.querySelector('textarea') as HTMLTextAreaElement, 'Sai số tiền');
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent === 'Từ chối'));
    await waitFor(() => post.mock.calls.length === 2);
    expect(post).toHaveBeenLastCalledWith('payments/refunds/31/reject', { note: 'Sai số tiền' });
  });

  it('the requester can withdraw (not reject) their own request; others cannot withdraw it', async () => {
    get.mockResolvedValue({ items: [refund({ id: 41 }), refund({ id: 42, requestedBy: 7, requestedByName: 'Kế toán A' })], total: 2, page: 1, pageSize: 20 });
    post.mockResolvedValue(undefined);
    await render(<RefundsPage />, '/payments/refunds', '/payments/refunds');
    await waitFor(() => body().textContent!.includes('Kế toán A'));
    const rows = [...body().querySelectorAll('tbody tr')];
    const texts = (tr: Element) => [...tr.querySelectorAll('button')].map((b) => b.textContent);
    expect(texts(rows[0])).toEqual(['Duyệt', 'Từ chối']);
    expect(texts(rows[1])).toEqual(['Rút yêu cầu', 'Duyệt']);
    await click([...rows[1].querySelectorAll('button')].find((b) => b.textContent === 'Rút yêu cầu'));
    await waitFor(() => !!dialog());
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent === 'Rút yêu cầu'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post).toHaveBeenCalledWith('payments/refunds/42/cancel', { note: null });
  });

  it('reads the contract and ALL status from the URL and hides decisions without payments.confirm', async () => {
    perms.delete('payments.confirm');
    get.mockImplementation(async (p: string) => (p === 'contracts/3' ? { id: 3, code: 'HD-3', title: 'HĐ' } : { items: [refund()], total: 1, page: 1, pageSize: 20 }));
    await render(<RefundsPage />, '/payments/refunds?contractId=3&status=ALL', '/payments/refunds');
    await waitFor(() => body().textContent!.includes('Khách hủy hạng mục'));
    const call = get.mock.calls.find((c) => c[0] === 'payments/refunds')!;
    expect(call[1]).toMatchObject({ contractId: 3, status: undefined });
    expect(button('Duyệt')).toBeUndefined();
  });

  it('shows the error state with retry', async () => {
    get.mockRejectedValue(new ApiError(500, { title: 'boom', status: 500 } as never));
    await render(<RefundsPage />, '/payments/refunds', '/payments/refunds');
    await waitFor(() => body().textContent!.includes('Lỗi máy chủ'));
  });
});

describe('PaymentDetailPage', () => {
  it('shows refunds and the refund action only while something is refundable', async () => {
    get.mockResolvedValue(payment());
    await render(<PaymentDetailPage />, '/payments/9', '/payments/:id');
    await waitFor(() => !!body().querySelector('[data-testid="payment-amounts"]'));
    expect(body().querySelector('[data-testid="payment-amounts"]')!.textContent).toContain('7.000.000');
    expect(body().textContent).toContain('Chờ duyệt');
    expect(button('Hoàn tiền')).toBeDefined();
  });
  it('hides the refund action on a fully refunded payment', async () => {
    get.mockResolvedValue(payment({ status: 'REFUNDED', refundedAmount: 10_000_000, refunds: [refund({ status: 'CONFIRMED', amount: 10_000_000 })] }));
    await render(<PaymentDetailPage />, '/payments/9', '/payments/:id');
    await waitFor(() => body().textContent!.includes('Đã hoàn tiền'));
    expect(button('Hoàn tiền')).toBeUndefined();
  });
});

describe('ContractDetailPage deployment condition banner', () => {
  const contract = { id: 3, code: 'HD-3', title: 'Hợp đồng A', contractType: 'NEW', customerId: 1, customerName: 'ACME', currency: 'VND', subTotal: 0, discountAmount: 0, vatAmount: 0, totalAmount: 0, status: 'IN_PROGRESS', items: [], paymentSchedules: [], payments: [] };
  it('warns with the date and links to the contract refunds', async () => {
    get.mockImplementation(async (p: string) => (p === 'contracts/3' ? { ...contract, deploymentConditionLostAt: '2026-12-10T03:00:00' } : { items: [], total: 0, page: 1, pageSize: 20 }));
    await render(<ContractDetailPage />, '/contracts/3', '/contracts/:id');
    await waitFor(() => !!body().querySelector('[data-testid="deployment-condition-lost"]'));
    const banner = body().querySelector('[data-testid="deployment-condition-lost"]')!;
    expect(banner.textContent).toContain('Điều kiện triển khai không còn đáp ứng do hoàn tiền từ 10/12/2026 — dự án vẫn chạy, cần quyết định của quản lý');
    expect(banner.querySelector('a')!.getAttribute('href')).toBe('/payments/refunds?contractId=3&status=ALL');
  });
  it('shows no banner when the condition holds', async () => {
    get.mockImplementation(async (p: string) => (p === 'contracts/3' ? { ...contract, deploymentConditionLostAt: null } : { items: [], total: 0, page: 1, pageSize: 20 }));
    await render(<ContractDetailPage />, '/contracts/3', '/contracts/:id');
    await waitFor(() => body().textContent!.includes('Hợp đồng A'));
    expect(body().querySelector('[data-testid="deployment-condition-lost"]')).toBeNull();
  });
});

describe('HolidaysPage SLA recalculation toast', () => {
  it('says how many open tickets were recalculated after a save and a delete', async () => {
    const h = { id: 1, date: '2026-09-02T00:00:00', name: 'Quốc khánh', rowVersion: 'AA' };
    get.mockResolvedValue([h]);
    put.mockResolvedValue({ ...h, ticketsRecalculated: 5 });
    del.mockResolvedValue({ ticketsRecalculated: 0 });
    await render(<HolidaysPage />);
    await waitFor(() => body().textContent!.includes('Quốc khánh'));
    expect(body().textContent).toContain('hạn đã qua không thay đổi');
    await click(body().querySelector('button[aria-label="Sửa"]'));
    await waitFor(() => !!dialog());
    await click(button('Lưu'));
    await waitFor(() => body().textContent!.includes('Đã lưu. Đã tính lại hạn SLA cho 5 ticket đang mở.'));
    await waitFor(() => !dialog());
    await click(body().querySelector('button[aria-label="Xóa"]'));
    await waitFor(() => !!dialog());
    await click([...dialog()!.querySelectorAll('button')].find((b) => b.textContent === 'Xác nhận'));
    await waitFor(() => body().textContent!.includes('Đã xóa. Không có ticket đang mở nào cần tính lại hạn SLA.'));
  });
});
